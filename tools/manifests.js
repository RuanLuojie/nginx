// 檢查宣告檔：marketplace.json 列的每個外掛，plugin.json 的 name 跟清單一樣、version 是 x.y.z；hooks.json、.mcp.json 有的話要是 JSON。
// 自動建置和推之前的檢查（tools/prepush.sh）都跑這一支。用法：在 repo 根目錄 node tools/manifests.js
const fs = require("fs");
const market = JSON.parse(fs.readFileSync(".claude-plugin/marketplace.json", "utf8"));
const errors = [];
for (const plugin of market.plugins) {
  const manifest = JSON.parse(fs.readFileSync(`${plugin.source}/.claude-plugin/plugin.json`, "utf8"));
  if (manifest.name !== plugin.name) errors.push(`${plugin.source}: plugin.json 的 name 是 ${manifest.name}，清單寫 ${plugin.name}`);
  if (!/^\d+\.\d+\.\d+$/.test(manifest.version || "")) errors.push(`${plugin.source}: version 不是 x.y.z（${manifest.version}）`);
  for (const extra of ["hooks/hooks.json", ".mcp.json"]) {
    const path = `${plugin.source}/${extra}`;
    if (fs.existsSync(path)) JSON.parse(fs.readFileSync(path, "utf8"));
  }
}
errors.forEach(error => console.log(`::error::${error}`));
process.exit(errors.length ? 1 : 0);

