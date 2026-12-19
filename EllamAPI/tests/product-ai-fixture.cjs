// Loopback-only deterministic Ollama response fixture. No upstream calls.
const http = require("node:http");
let analyses = 0;
const server = http.createServer(async (req, res) => {
  res.setHeader("Content-Type","application/json");
  if (req.url === "/health") return res.end('{"ok":true}');
  if (req.url === "/api/show") return res.end('{"model":"fixture","capabilities":["completion"]}');
  if (req.url !== "/api/chat") { res.writeHead(404); return res.end(); }
  const chunks = [];
  for await (const chunk of req) chunks.push(chunk);
  const input = JSON.parse(Buffer.concat(chunks).toString());
  const proposal = input.format.properties.questions;
  const facts = JSON.parse(input.messages[1].content).confirmedFacts ?? [];
  if (proposal && facts.some(f => f.includes("unconfirmed"))) {
    res.writeHead(400); return res.end();
  }
  const content = proposal ? { questions: [
    "چند کاربر نیاز دارید؟", "این محصول چند کاربر دارد؟", "چند كاربر دارد?",
    "حداکثر ظرفیت نصب این محصول چقدر است؟", "این محصول روی چه سیستم‌هایی کار می‌کند؟"
  ] } : { suggestions: [{ key: "features", value: "unconfirmed", evidence: ++analyses === 1 ? "Lifecycle test" : "not in the product" }] };
  res.end(JSON.stringify({done:true,message:{content:JSON.stringify(content)}}));
});
server.listen(15181,"127.0.0.1");
