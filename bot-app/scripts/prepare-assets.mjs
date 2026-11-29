import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const appRoot = path.resolve(here, "..");
const repoRoot = path.resolve(appRoot, "..");
const publicRoot = path.join(appRoot, "public");

function copyTree(source, destination) {
  if (!fs.existsSync(source)) {
    throw new Error("Не найдена папка с ресурсами: " + source);
  }
  fs.mkdirSync(destination, { recursive: true });
  for (const entry of fs.readdirSync(source, { withFileTypes: true })) {
    const from = path.join(source, entry.name);
    const to = path.join(destination, entry.name);
    if (entry.isDirectory()) copyTree(from, to);
    else if (entry.isFile()) fs.copyFileSync(from, to);
  }
}

fs.rmSync(path.join(publicRoot, "pieces"), { recursive: true, force: true });
fs.rmSync(path.join(publicRoot, "sounds"), { recursive: true, force: true });

copyTree(path.join(repoRoot, "pieces", "cburnett"), path.join(publicRoot, "pieces", "cburnett"));
copyTree(path.join(repoRoot, "pieces", "cburnett-v2"), path.join(publicRoot, "pieces", "cburnett-v2"));
copyTree(path.join(repoRoot, "sounds"), path.join(publicRoot, "sounds"));

console.log("Chess piece sets and CC0 move sounds copied into the desktop build.");