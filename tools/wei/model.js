// 把 embeddinggemma 的 ONNX 權重換成 wei 讀的樣子：每個檔不到 100 MB（GitHub 的單檔上限），index.json 寫每一塊在哪個檔、什麼形狀
// 用法：node tools/wei/model.js <放 model_quantized.onnx、model_quantized.onnx_data 的資料夾> <放到哪個資料夾>
const fs = require('fs');
const path = require('path');

const [from, to] = process.argv.slice(2);
const graph = fs.readFileSync(path.join(from, 'model_quantized.onnx'));
const limit = 98_000_000;

// ONNX 是 protobuf：讀成一串 [欄位, 值]，一段一段的值是 [開頭, 結尾]
const number = (at) => {
  let value = 0n;
  let shift = 0n;
  for (;;) {
    const byte = graph[at.i++];
    value |= BigInt(byte & 127) << shift;
    if (byte < 128) return Number(value);
    shift += 7n;
  }
};
const read = ([start, end]) => {
  const found = [];
  const at = { i: start };
  while (at.i < end) {
    const tag = number(at);
    const wire = tag & 7;
    if (wire === 0) found.push([tag >> 3, number(at)]);
    else {
      const length = wire === 2 ? number(at) : wire === 5 ? 4 : 8;
      found.push([tag >> 3, [at.i, at.i + length]]);
      at.i += length;
    }
  }
  return found;
};
const all = (message, field) => message.filter(([key]) => key === field).map(([, value]) => value);
const text = ([start, end]) => graph.toString('utf8', start, end);

const [whole] = all(read([0, graph.length]), 7);
const parts = read(whole);
const tensors = new Map(all(parts, 5).map((one) => {
  const tensor = read(one);
  const outside = Object.fromEntries(all(tensor, 13).map((entry) => { const pair = read(entry); return [text(all(pair, 1)[0]), text(all(pair, 2)[0])]; }));
  const shape = all(tensor, 1).flatMap((dim) => {
    if (typeof dim === 'number') return [dim];
    const at = { i: dim[0] };
    const packed = [];
    while (at.i < dim[1]) packed.push(number(at));
    return packed;
  });
  return [text(all(tensor, 8)[0]), { shape, outside, raw: all(tensor, 9)[0] }];
}));

// 每一塊要的：八位元的附比例和零點，正規化的是浮點
const blocks = [];
for (const node of all(parts, 1).map(read).filter((one) => text(all(one, 4)[0]) === 'DequantizeLinear')) {
  const [weight, scale, zero] = all(node, 1).map(text);
  const name = weight.replace(/^\/model\/st\/|^model\.|\.MatMul|\.weight_quantized$|_quantized$/g, '');
  blocks.push({ name, weight: tensors.get(weight), scale: graph.readFloatLE(tensors.get(scale).raw[0]), zero: graph.readInt8(tensors.get(zero).raw[0]) });
}
for (const [name, weight] of tensors) if (/norm.*\.weight$/.test(name) && weight.outside.offset) blocks.push({ name: name.replace(/^model\.|\.layernorm\.weight$|\.weight$/g, ''), weight });

fs.mkdirSync(to, { recursive: true });
const source = fs.openSync(path.join(from, 'model_quantized.onnx_data'), 'r');
const index = {};
let file = 0;
let used = limit;
let target;
for (const { name, weight, scale, zero } of blocks) {
  const row = weight.shape.slice(1).reduce((a, b) => a * b, 1) * (scale === undefined ? 4 : 1);
  index[name] = { shape: weight.shape, scale, zero, pieces: [] };
  let done = 0;
  while (done < weight.shape[0]) {
    // 一塊放不下就換檔；比一個檔大的（每個字的向量）照列切開
    if (used + row * weight.shape[0] > limit && (used + row > limit || used > 0 && row * weight.shape[0] <= limit)) {
      file += 1;
      used = 0;
      target = fs.openSync(path.join(to, `weights-${file}.bin`), 'w');
    }
    const rows = Math.min(weight.shape[0] - done, Math.floor((limit - used) / row));
    const bytes = Buffer.alloc(rows * row);
    fs.readSync(source, bytes, 0, bytes.length, Number(weight.outside.offset) + done * row);
    fs.writeSync(target, bytes);
    index[name].pieces.push({ file: `weights-${file}.bin`, offset: used, row: done });
    done += rows;
    used += bytes.length;
  }
}
fs.writeFileSync(path.join(to, 'index.json'), JSON.stringify(index));
console.log(`${Object.keys(index).length} 塊，${file} 個檔`);
