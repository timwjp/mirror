import dotenv from "dotenv";
import express from "express";
import { createDecartClient } from "@decartai/sdk";

const app = express();
const port = Number(process.env.PORT || 8787);

app.disable("x-powered-by");
app.use(express.json({ limit: "32kb" }));

function loadLocalConfig() {
  // Reload so the user can create/edit .env after starting the dev server.
  dotenv.config({ override: true, quiet: true });
}

app.get("/api/health", (_req, res) => {
  loadLocalConfig();
  res.json({ ready: Boolean(process.env.DECART_API_KEY), provider: "decart" });
});

app.post("/api/realtime-token", async (_req, res) => {
  loadLocalConfig();
  const apiKey = process.env.DECART_API_KEY?.trim();
  if (!apiKey || apiKey === "replace_me") {
    return res.status(503).json({ error: "本机未配置 DECART_API_KEY" });
  }

  try {
    const client = createDecartClient({ apiKey });
    const token = await client.tokens.create();
    const ephemeralKey = token.apiKey ?? token.key ?? token.token;
    if (!ephemeralKey) throw new Error("Decart token API 未返回预期的临时凭证字段");
    res.set("Cache-Control", "no-store").json({ apiKey: ephemeralKey });
  } catch (error) {
    console.error("Decart token creation failed:", error?.message || error);
    res.status(502).json({ error: "Decart 临时凭证创建失败。请检查 API Key、账号权限和额度。" });
  }
});

app.listen(port, "127.0.0.1", () => {
  console.log(`MirrorX Decart token service listening on http://127.0.0.1:${port}`);
  if (!process.env.DECART_API_KEY) console.warn("DECART_API_KEY is not configured; copy .env.example to .env and add your key.");
});
