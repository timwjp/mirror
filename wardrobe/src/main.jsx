import React from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App.jsx";
import "./styles.css";
import "./mirrorx.css";

createRoot(document.getElementById("root")).render(
  <React.StrictMode>
    <nav className="mirrorx-nav" aria-label="MirrorX 模式">
      <strong>MirrorX · AI 衣橱</strong>
      <a href="http://localhost:4173">打开实时云端试衣 ↗</a>
      <span>导入照片 → 提取单品 → 审核 → 生成上身预览。返回 Unity 可继续 3D 试衣。</span>
    </nav>
    <App />
  </React.StrictMode>,
);

if ("serviceWorker" in navigator && import.meta.env.PROD) {
  window.addEventListener("load", () => navigator.serviceWorker.register("/sw.js"));
}
