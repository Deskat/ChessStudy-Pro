import { Chess } from "chess.js";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import "./style.css";

const $ = (id) => document.getElementById(id);
const files = ["a", "b", "c", "d", "e", "f", "g", "h"];
const defaults = {
  theme: "green",
  pieces: "cburnett",
  coordinates: true,
  legalMoves: true,
  lastMove: true,
  sound: true,
  autoQueen: true,
  autoFlip: true,
  threads: 4,
  hash: 256
};

function loadSettings() {
  try {
    return { ...defaults, ...JSON.parse(localStorage.getItem("deskat-chess-settings") || "{}") };
  } catch {
    return { ...defaults };
  }
}

const state = {
  game: new Chess(),
  settings: loadSettings(),
  playerColor: "w",
  botColor: "b",
  boardFlipped: false,
  elo: 1200,
  selected: null,
  legalMoves: [],
  lastMove: null,
  captured: { w: [], b: [] },
  finished: false,
  pendingBot: false,
  pendingPromotion: null,
  clockStarted: false,
  clockStamp: Date.now(),
  baseSeconds: 600,
  incrementSeconds: 0,
  remaining: { w: 600, b: 600 },
  engineReady: false,
  engineBootPromise: null,
  waiters: { uciok: [], readyok: [] },
  bestMoveWaiters: [],
  engineSearching: false,
  botMoveTimer: null,
  gameVersion: 0,
  dragFrom: null,
  unlisten: []
};

function setStatus(message, kind = "normal") {
  $("gameStatus").textContent = message;
  $("engineState").textContent = kind === "error" ? "Ошибка движка" : (state.engineReady ? "Stockfish готов" : "Подключение движка");
  $("engineDot").classList.toggle("ready", state.engineReady);
  $("engineDot").classList.toggle("error", kind === "error");
  $("gameStatus").classList.toggle("status-error", kind === "error");
}

function waitForToken(token, timeout = 12000) {
  return new Promise((resolve, reject) => {
    const entry = {
      resolve,
      reject,
      timer: setTimeout(() => {
        const queue = state.waiters[token] || [];
        const index = queue.indexOf(entry);
        if (index >= 0) queue.splice(index, 1);
        reject(new Error("Stockfish не ответил на команду " + token));
      }, timeout)
    };
    state.waiters[token].push(entry);
  });
}

function resolveToken(token) {
  const queue = state.waiters[token] || [];
  while (queue.length) {
    const entry = queue.shift();
    clearTimeout(entry.timer);
    entry.resolve();
  }
}

async function sendEngine(command) {
  await invoke("send_engine_command", { command });
}

async function sendAndWait(command, token) {
  const response = waitForToken(token);
  await sendEngine(command);
  await response;
}

function waitForBestMove(timeout = 6000) {
  return new Promise((resolve, reject) => {
    const entry = {
      resolve,
      reject,
      timer: setTimeout(() => {
        const index = state.bestMoveWaiters.indexOf(entry);
        if (index >= 0) state.bestMoveWaiters.splice(index, 1);
        reject(new Error("Stockfish не подтвердил остановку поиска."));
      }, timeout)
    };
    state.bestMoveWaiters.push(entry);
  });
}

function resolveBestMove(line) {
  const entry = state.bestMoveWaiters.shift();
  if (!entry) return;
  clearTimeout(entry.timer);
  entry.resolve(line);
}

async function stopBotSearch() {
  state.pendingBot = false;
  if (state.botMoveTimer) clearTimeout(state.botMoveTimer);
  state.botMoveTimer = null;
  if (!state.engineSearching || !state.engineReady) {
    state.engineSearching = false;
    return;
  }
  const stopped = waitForBestMove();
  await sendEngine("stop");
  await stopped;
  state.engineSearching = false;
}

function handleEngineLine(rawLine) {
  const line = String(rawLine || "").trim();
  if (line === "uciok") resolveToken("uciok");
  if (line === "readyok") resolveToken("readyok");
  if (line.startsWith("bestmove ")) {
    state.engineSearching = false;
    if (state.botMoveTimer) clearTimeout(state.botMoveTimer);
    state.botMoveTimer = null;
    resolveBestMove(line);
  }
  if (line.startsWith("bestmove ") && state.pendingBot) {
    state.pendingBot = false;
    const match = line.match(/^bestmove\s+([a-h][1-8][a-h][1-8][qrbn]?)/);
    if (!match) {
      if (!state.game.isGameOver()) setStatus("Stockfish не вернул допустимый ход.", "error");
      renderBoard();
      return;
    }
    applyBotMove(match[1]).catch((error) => {
      setStatus("Ошибка хода Stockfish: " + error.message, "error");
    });
  }
}

async function bootEngine() {
  setStatus("Запуск локального Stockfish 19…");
  state.unlisten.push(await listen("engine-message", (event) => handleEngineLine(event.payload)));
  state.unlisten.push(await listen("engine-error", (event) => {
    const message = String(event.payload || "Неизвестная ошибка движка");
    setStatus("Stockfish: " + message, "error");
  }));
  state.unlisten.push(await listen("engine-exit", (event) => {
    state.engineReady = false;
    state.pendingBot = false;
    state.engineSearching = false;
    if (state.botMoveTimer) clearTimeout(state.botMoveTimer);
    state.botMoveTimer = null;
    setStatus(String(event.payload || "Процесс Stockfish завершился."), "error");
    renderBoard();
  }));
  await invoke("start_engine");
  setStatus("Проверка связи с Stockfish — ожидание ответа UCI…");
  await sendAndWait("uci", "uciok");
  await sendAndWait("isready", "readyok");
  state.engineReady = true;
  $("engineState").textContent = "Stockfish готов";
  $("engineDot").classList.add("ready");
  setStatus("Движок готов. Можно начинать партию.");
}

function parseClock(value) {
  const parts = String(value).split("+").map(Number);
  const base = Math.max(0, Number.isFinite(parts[0]) ? parts[0] : 0) * 60;
  const increment = Math.max(0, Number.isFinite(parts[1]) ? parts[1] : 0);
  return { base, increment };
}

function updateElo(value) {
  const parsed = Math.max(0, Math.min(3000, Math.round(Number(value) || 0)));
  state.elo = parsed;
  $("eloRange").value = String(parsed);
  $("eloNumber").value = String(parsed);
  $("eloLabel").textContent = String(parsed);
  $("botEloBadge").textContent = String(parsed);
}

function formatClock(seconds) {
  if (state.baseSeconds === 0) return "∞";
  const safe = Math.max(0, Math.ceil(seconds));
  const minutes = Math.floor(safe / 60);
  const rest = safe % 60;
  return String(minutes).padStart(2, "0") + ":" + String(rest).padStart(2, "0");
}

function updateClocks() {
  if (state.clockStarted && !state.finished && state.baseSeconds > 0) {
    const now = Date.now();
    const elapsed = Math.max(0, (now - state.clockStamp) / 1000);
    const side = state.game.turn();
    state.remaining[side] = Math.max(0, state.remaining[side] - elapsed);
    state.clockStamp = now;
    if (state.remaining[side] <= 0) {
      const winner = side === "w" ? "b" : "w";
      finishByTimeout(winner);
    }
  }
  renderClocks();
}

function renderClocks() {
  const bot = $("botClock");
  const player = $("playerClock");
  bot.textContent = formatClock(state.remaining[state.botColor]);
  player.textContent = formatClock(state.remaining[state.playerColor]);
  bot.classList.toggle("clock-active", state.clockStarted && !state.finished && state.game.turn() === state.botColor);
  player.classList.toggle("clock-active", state.clockStarted && !state.finished && state.game.turn() === state.playerColor);
  bot.classList.toggle("clock-low", state.baseSeconds > 0 && state.remaining[state.botColor] < 15);
  player.classList.toggle("clock-low", state.baseSeconds > 0 && state.remaining[state.playerColor] < 15);
}

function applySettings() {
  document.body.dataset.boardTheme = state.settings.theme;
  document.body.dataset.pieceSet = state.settings.pieces;
  renderBoard();
}

function pieceImage(piece) {
  if (!piece) return "";
  const color = piece.color === "w" ? "w" : "b";
  return "/pieces/" + state.settings.pieces + "/" + color + piece.type.toUpperCase() + ".svg";
}

function renderBoard() {
  const board = $("board");
  const whiteBottom = (state.settings.autoFlip ? state.playerColor === "w" : true) !== state.boardFlipped;
  const ranks = whiteBottom ? [8, 7, 6, 5, 4, 3, 2, 1] : [1, 2, 3, 4, 5, 6, 7, 8];
  const orderedFiles = whiteBottom ? files : [...files].reverse();
  const checkSquare = state.game.isCheck() ? findKingSquare(state.game.turn()) : null;
  let html = "";
  ranks.forEach((rank, rowIndex) => {
    orderedFiles.forEach((file, columnIndex) => {
      const square = file + rank;
      const piece = state.game.get(square);
      const dark = (files.indexOf(file) + rank) % 2 === 1;
      const isSelected = state.selected === square;
      const isLegal = state.settings.legalMoves && state.legalMoves.some((move) => move.to === square);
      const isLast = state.settings.lastMove && state.lastMove && (state.lastMove.from === square || state.lastMove.to === square);
      const isCheck = checkSquare === square;
      const classes = ["square", dark ? "dark-square" : "light-square"];
      if (isSelected) classes.push("selected-square");
      if (isLegal) classes.push(piece ? "legal-capture" : "legal-target");
      if (isLast) classes.push("last-square");
      if (isCheck) classes.push("check-square");
      const rankLabel = state.settings.coordinates && columnIndex === 0 ? '<span class="rank-coordinate">' + rank + "</span>" : "";
      const fileLabel = state.settings.coordinates && rowIndex === 7 ? '<span class="file-coordinate">' + file + "</span>" : "";
      const image = piece
        ? '<img class="piece-image" draggable="true" data-square="' + square + '" alt="' + (piece.color === "w" ? "Белая " : "Чёрная ") + piece.type + '" src="' + pieceImage(piece) + '">'
        : "";
      html += '<button type="button" class="' + classes.join(" ") + '" data-square="' + square + '" role="gridcell" aria-label="' + square + '">' + rankLabel + image + fileLabel + "</button>";
    });
  });
  board.innerHTML = html;
  board.setAttribute("aria-busy", state.pendingBot ? "true" : "false");
}

function findKingSquare(color) {
  for (const rank of [8, 7, 6, 5, 4, 3, 2, 1]) {
    for (const file of files) {
      const square = file + rank;
      const piece = state.game.get(square);
      if (piece && piece.type === "k" && piece.color === color) return square;
    }
  }
  return null;
}

function renderMoveList() {
  const history = state.game.history({ verbose: true });
  $("moveCounter").textContent = Math.ceil(history.length / 2) + " ходов";
  if (!history.length) {
    $("moveList").innerHTML = '<div class="empty-moves">Сделайте первый ход, чтобы начать партию</div>';
    return;
  }
  let html = "";
  for (let index = 0; index < history.length; index += 2) {
    const number = Math.floor(index / 2) + 1;
    const white = history[index] ? history[index].san : "";
    const black = history[index + 1] ? history[index + 1].san : "";
    const activeWhite = index === history.length - 1 ? " active-san" : "";
    const activeBlack = index + 1 === history.length - 1 ? " active-san" : "";
    html += '<div class="move-row"><span class="move-number">' + number + ".</span><span class=\"move-san" + activeWhite + '">' + white + '</span><span class="move-san' + activeBlack + '">' + black + "</span></div>";
  }
  $("moveList").innerHTML = html;
  $("moveList").scrollTop = $("moveList").scrollHeight;
}

function renderCaptured() {
  function images(items) {
    return items.map((piece) => '<img src="/pieces/' + state.settings.pieces + "/" + piece.color + piece.type.toUpperCase() + '.svg" alt="">').join("");
  }
  $("capturedBot").innerHTML = images(state.captured[state.playerColor]);
  $("capturedPlayer").innerHTML = images(state.captured[state.botColor]);
}

function renderParticipants() {
  $("playerSubtitle").textContent = state.playerColor === "w" ? "Белые" : "Чёрные";
  $("botSubtitle").innerHTML = "Единственный соперник · <b>" + state.elo + "</b> Elo";
  $("botEloBadge").textContent = String(state.elo);
}

function renderAll() {
  renderBoard();
  renderMoveList();
  renderCaptured();
  renderParticipants();
  renderClocks();
}

function updateStatusForTurn() {
  if (state.finished) return;
  if (state.game.isCheck()) {
    setStatus(state.game.turn() === state.playerColor ? "Шах! Ваш ход." : "Stockfish под шахом.");
  } else if (state.game.turn() === state.playerColor) {
    setStatus("Ваш ход.");
  } else {
    setStatus("Stockfish обдумывает ход…");
  }
}

function playSound(file, volume = 0.65) {
  if (!state.settings.sound) return;
  const audio = new Audio("/sounds/lichess/" + file + ".mp3");
  audio.volume = volume;
  audio.play().catch(() => {});
}

function playMoveSound(move) {
  if (!state.settings.sound) return;
  if (move.san.includes("+")) {
    playSound("Check", 0.72);
  } else if (move.captured) {
    playSound("Capture", 0.72);
  } else {
    playSound("Move", 0.55);
  }
}

function recordMove(move) {
  state.lastMove = { from: move.from, to: move.to };
  state.selected = null;
  state.legalMoves = [];
  if (move.captured) {
    const capturedColor = move.color === "w" ? "b" : "w";
    state.captured[move.color].push({ color: capturedColor, type: move.captured });
  }
  playMoveSound(move);
  renderAll();
  if (state.game.isGameOver()) {
    finishFromPosition();
    return;
  }
  updateStatusForTurn();
  if (state.game.turn() === state.botColor) requestBotMove();
}

function beforeMove() {
  updateClocks();
  return !state.finished;
}

function playUserMove(from, to, promotion = "q") {
  if (state.finished || state.pendingBot || state.game.turn() !== state.playerColor) return;
  if (!beforeMove()) return;
  let move;
  try {
    move = state.game.move({ from, to, promotion });
  } catch {
    return;
  }
  if (!move) return;
  if (!state.clockStarted) state.clockStarted = true;
  if (state.baseSeconds > 0) state.remaining[move.color] += state.incrementSeconds;
  state.clockStamp = Date.now();
  recordMove(move);
}

function tryMove(from, to) {
  if (!from || !to || state.finished || state.pendingBot || state.game.turn() !== state.playerColor) return;
  const options = state.game.moves({ square: from, verbose: true }).filter((move) => move.to === to);
  if (!options.length) return;
  if (options.some((move) => move.promotion)) {
    if (state.settings.autoQueen) playUserMove(from, to, "q");
    else showPromotion(from, to);
    return;
  }
  playUserMove(from, to);
}

function handleSquareClick(square) {
  if (state.finished || state.pendingBot || state.game.turn() !== state.playerColor) return;
  const piece = state.game.get(square);
  if (state.selected) {
    if (state.selected === square) {
      state.selected = null;
      state.legalMoves = [];
      renderBoard();
      return;
    }
    const canMove = state.legalMoves.some((move) => move.to === square);
    if (canMove) {
      tryMove(state.selected, square);
      return;
    }
  }
  if (piece && piece.color === state.playerColor) {
    state.selected = square;
    state.legalMoves = state.game.moves({ square, verbose: true });
  } else {
    state.selected = null;
    state.legalMoves = [];
  }
  renderBoard();
}

function showPromotion(from, to) {
  state.pendingPromotion = { from, to };
  $("promotionChoices").innerHTML = ["q", "r", "b", "n"].map((type) => {
    const color = state.playerColor === "w" ? "w" : "b";
    return '<button class="promotion-choice" type="button" data-promotion="' + type + '"><img src="/pieces/' + state.settings.pieces + "/" + color + type.toUpperCase() + '.svg" alt="' + type + '"></button>';
  }).join("");
  $("promotionOverlay").hidden = false;
}

function closePromotion() {
  $("promotionOverlay").hidden = true;
  state.pendingPromotion = null;
}

function setupBoardEvents() {
  $("board").addEventListener("click", (event) => {
    const square = event.target.closest("[data-square]");
    if (square) handleSquareClick(square.dataset.square);
  });
  $("board").addEventListener("dragstart", (event) => {
    const piece = event.target.closest(".piece-image");
    if (!piece || state.finished || state.pendingBot || state.game.turn() !== state.playerColor) {
      event.preventDefault();
      return;
    }
    const source = piece.dataset.square;
    const chessPiece = state.game.get(source);
    if (!chessPiece || chessPiece.color !== state.playerColor) {
      event.preventDefault();
      return;
    }
    state.dragFrom = source;
    state.selected = source;
    state.legalMoves = state.game.moves({ square: source, verbose: true });
    event.dataTransfer.setData("text/plain", source);
    event.dataTransfer.effectAllowed = "move";
    renderBoard();
  });
  $("board").addEventListener("dragover", (event) => {
    if (event.target.closest(".square")) event.preventDefault();
  });
  $("board").addEventListener("drop", (event) => {
    const target = event.target.closest(".square");
    if (!target) return;
    event.preventDefault();
    const from = state.dragFrom || event.dataTransfer.getData("text/plain");
    const to = target.dataset.square;
    state.dragFrom = null;
    if (from && to) tryMove(from, to);
  });
  $("board").addEventListener("dragend", () => {
    state.dragFrom = null;
  });
}

function showPromotionResult(moveType) {
  const pending = state.pendingPromotion;
  closePromotion();
  if (pending) playUserMove(pending.from, pending.to, moveType);
}

function finishFromPosition() {
  if (state.game.isCheckmate()) {
    const winner = state.game.turn() === "w" ? "b" : "w";
    const won = winner === state.playerColor;
    showGameOver(won ? "Вы победили!" : "Stockfish победил", "Мат. " + (won ? "Отличная партия." : "Сыграйте ещё раз и попробуйте другой уровень."));
    return;
  }
  if (state.game.isDraw()) {
    showGameOver("Ничья", "Партия завершилась вничью.");
    return;
  }
  showGameOver("Партия завершена", "Игра окончена.");
}

function finishByTimeout(winner) {
  if (state.finished) return;
  state.finished = true;
  state.pendingBot = false;
  showGameOver(winner === state.playerColor ? "Вы победили!" : "Stockfish победил", "Время на часах закончилось.");
  renderClocks();
}

function showGameOver(title, message) {
  if (!state.finished) playSound("GenericNotify", 0.75);
  state.finished = true;
  state.pendingBot = false;
  $("gameOverTitle").textContent = title;
  $("gameOverText").textContent = message;
  $("gameOverOverlay").hidden = false;
  $("engineDot").classList.add("ready");
  renderBoard();
  renderClocks();
}

function requestBotMove() {
  if (state.finished || state.pendingBot || state.game.isGameOver()) return;
  const requestedVersion = state.gameVersion;
  state.pendingBot = true;
  if (!state.engineReady) setStatus("Ожидание запуска Stockfish 19…");
  else updateStatusForTurn();
  renderBoard();
  (async () => {
    await state.engineBootPromise;
    if (state.finished || !state.pendingBot || requestedVersion !== state.gameVersion) return;
    await sendEngine("setoption name Threads value " + state.settings.threads);
    await sendEngine("setoption name Hash value " + state.settings.hash);
    await sendEngine("setoption name MultiPV value 1");
    if (state.elo >= 1320) {
      await sendEngine("setoption name UCI_LimitStrength value true");
      await sendEngine("setoption name UCI_Elo value " + state.elo);
      await sendEngine("setoption name Skill Level value 20");
    } else {
      await sendEngine("setoption name UCI_LimitStrength value false");
      await sendEngine("setoption name Skill Level value " + Math.max(0, Math.min(19, Math.round(state.elo / 1320 * 19))));
    }
    await sendAndWait("isready", "readyok");
    if (state.finished || !state.pendingBot || requestedVersion !== state.gameVersion) return;
    await sendEngine("position fen " + state.game.fen());
    if (state.finished || !state.pendingBot || requestedVersion !== state.gameVersion) return;
    const timeLeft = state.baseSeconds > 0 ? state.remaining[state.botColor] : 0;
    let thinkingMs = 320 + Math.round((state.elo / 3000) * 1450);
    if (timeLeft > 0) thinkingMs = Math.max(150, Math.min(thinkingMs, Math.floor(timeLeft * 1000 / 18)));
    state.engineSearching = true;
    setStatus("Stockfish обдумывает ответный ход…");
    state.botMoveTimer = setTimeout(() => {
      if (!state.pendingBot || requestedVersion !== state.gameVersion) return;
      state.pendingBot = false;
      setStatus("Stockfish не прислал ответ за 15 секунд. Проверьте подключение движка.", "error");
      renderBoard();
    }, 15000);
    await sendEngine("go movetime " + thinkingMs);
  })().catch((error) => {
    if (requestedVersion !== state.gameVersion) return;
    state.pendingBot = false;
    if (state.botMoveTimer) clearTimeout(state.botMoveTimer);
    state.botMoveTimer = null;
    state.engineSearching = false;
    setStatus("Не удалось получить ход Stockfish: " + error.message, "error");
    renderBoard();
  });
}

async function applyBotMove(uci) {
  if (state.finished || state.game.turn() !== state.botColor) return;
  if (!beforeMove()) return;
  let chosen = uci;
  if (state.elo < 1320) {
    const weakness = (1320 - state.elo) / 1320;
    if (Math.random() < weakness) {
      const legalMoves = state.game.moves({ verbose: true });
      const alternatives = legalMoves.filter((move) => move.from + move.to + (move.promotion || "") !== uci);
      if (alternatives.length) {
        const randomMove = alternatives[Math.floor(Math.random() * alternatives.length)];
        chosen = randomMove.from + randomMove.to + (randomMove.promotion || "");
      }
    }
  }
  const moveData = { from: chosen.slice(0, 2), to: chosen.slice(2, 4) };
  if (chosen.length > 4) moveData.promotion = chosen[4];
  let move;
  try {
    move = state.game.move(moveData);
  } catch {
    move = null;
  }
  if (!move) {
    state.pendingBot = false;
    setStatus("Stockfish вернул ход, который не прошёл проверку правил.", "error");
    renderBoard();
    return;
  }
  if (state.baseSeconds > 0) state.remaining[move.color] += state.incrementSeconds;
  state.clockStamp = Date.now();
  recordMove(move);
}

function resetClock() {
  const parsed = parseClock($("timeSelect").value);
  state.baseSeconds = parsed.base;
  state.incrementSeconds = parsed.increment;
  state.remaining = { w: parsed.base, b: parsed.base };
  state.clockStarted = false;
  state.clockStamp = Date.now();
}

async function newGame() {
  state.gameVersion += 1;
  try {
    await stopBotSearch();
  } catch (error) {
    state.engineSearching = false;
    setStatus("Не удалось корректно остановить предыдущий поиск: " + error.message, "error");
  }
  const requestedSide = $("sideSelect").value;
  state.playerColor = requestedSide === "random" ? (Math.random() < 0.5 ? "w" : "b") : (requestedSide === "black" ? "b" : "w");
  state.botColor = state.playerColor === "w" ? "b" : "w";
  state.boardFlipped = false;
  state.game = new Chess();
  state.selected = null;
  state.legalMoves = [];
  state.lastMove = null;
  state.captured = { w: [], b: [] };
  state.finished = false;
  state.pendingBot = false;
  state.pendingPromotion = null;
  $("gameOverOverlay").hidden = true;
  $("promotionOverlay").hidden = true;
  updateElo($("eloRange").value);
  resetClock();
  if (state.playerColor === "b") {
    state.clockStarted = true;
    state.clockStamp = Date.now();
  }
  renderAll();
  if (state.playerColor === "b") {
    setStatus("Stockfish делает первый ход…");
    requestBotMove();
  } else {
    setStatus("Ваш ход. Сделайте первый ход белыми.");
  }
}

async function undoMove() {
  if (state.pendingBot || state.engineSearching) {
    state.gameVersion += 1;
    try { await stopBotSearch(); } catch {}
  }
  if (!state.game.history().length) return;
  $("gameOverOverlay").hidden = true;
  state.game.undo();
  if (state.game.turn() !== state.playerColor && state.game.history().length) state.game.undo();
  state.lastMove = null;
  const history = state.game.history({ verbose: true });
  if (history.length) {
    const last = history[history.length - 1];
    state.lastMove = { from: last.from, to: last.to };
  }
  state.captured = { w: [], b: [] };
  for (const move of history) {
    if (move.captured) {
      const capturedColor = move.color === "w" ? "b" : "w";
      state.captured[move.color].push({ color: capturedColor, type: move.captured });
    }
  }
  state.finished = false;
  resetClock();
  renderAll();
  setStatus("Ход отменён. Ваш ход.");
}

function openSettings() {
  $("themeSelect").value = state.settings.theme;
  $("piecesSelect").value = state.settings.pieces;
  $("coordsToggle").checked = state.settings.coordinates;
  $("hintsToggle").checked = state.settings.legalMoves;
  $("lastMoveToggle").checked = state.settings.lastMove;
  $("soundToggle").checked = state.settings.sound;
  $("autoQueenToggle").checked = state.settings.autoQueen;
  $("flipToggle").checked = state.settings.autoFlip;
  $("threadsSelect").value = String(state.settings.threads);
  $("hashSelect").value = String(state.settings.hash);
  $("settingsOverlay").hidden = false;
}

function closeSettings() {
  $("settingsOverlay").hidden = true;
}

function saveSettings() {
  state.settings = {
    theme: $("themeSelect").value,
    pieces: $("piecesSelect").value,
    coordinates: $("coordsToggle").checked,
    legalMoves: $("hintsToggle").checked,
    lastMove: $("lastMoveToggle").checked,
    sound: $("soundToggle").checked,
    autoQueen: $("autoQueenToggle").checked,
    autoFlip: $("flipToggle").checked,
    threads: Number($("threadsSelect").value),
    hash: Number($("hashSelect").value)
  };
  localStorage.setItem("deskat-chess-settings", JSON.stringify(state.settings));
  applySettings();
  renderCaptured();
  closeSettings();
  setStatus("Настройки сохранены. Параметры движка применятся со следующего хода.");
}

function flipBoard() {
  state.boardFlipped = !state.boardFlipped;
  renderAll();
}

function resign() {
  if (state.finished || !state.game.history().length) return;
  showGameOver("Вы сдались", "В этой партии победил Stockfish.");
}

function bindEvents() {
  $("eloRange").addEventListener("input", (event) => updateElo(event.target.value));
  $("eloNumber").addEventListener("change", (event) => updateElo(event.target.value));
  $("newGameBtn").addEventListener("click", newGame);
  $("playAgainBtn").addEventListener("click", newGame);
  $("undoBtn").addEventListener("click", undoMove);
  $("resignBtn").addEventListener("click", resign);
  $("flipBtn").addEventListener("click", flipBoard);
  $("settingsBtn").addEventListener("click", openSettings);
  $("closeSettings").addEventListener("click", closeSettings);
  $("saveSettingsBtn").addEventListener("click", saveSettings);
  $("settingsOverlay").addEventListener("click", (event) => {
    if (event.target === $("settingsOverlay")) closeSettings();
  });
  $("promotionOverlay").addEventListener("click", (event) => {
    const choice = event.target.closest("[data-promotion]");
    if (choice) showPromotionResult(choice.dataset.promotion);
    if (event.target === $("promotionOverlay")) closePromotion();
  });
  $("themeSelect").addEventListener("change", () => {
    document.body.dataset.boardTheme = $("themeSelect").value;
  });
  $("piecesSelect").addEventListener("change", () => {
    document.body.dataset.pieceSet = $("piecesSelect").value;
  });
  setupBoardEvents();
}

bindEvents();
applySettings();
updateElo(1200);
renderAll();
setInterval(updateClocks, 250);

state.engineBootPromise = bootEngine()
  .then(() => {
    if (!state.game.history().length) setStatus("Stockfish готов. Настройте соперника и начните партию.");
  })
  .catch((error) => {
    state.engineReady = false;
    setStatus("Не удалось запустить Stockfish: " + error.message, "error");
    $("engineState").textContent = "Ошибка движка";
    $("engineDot").classList.add("error");
  });

newGame();

window.addEventListener("beforeunload", () => {
  for (const unlisten of state.unlisten) {
    try { unlisten(); } catch {}
  }
  invoke("stop_engine").catch(() => {});
});