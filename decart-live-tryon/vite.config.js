import { defineConfig } from "vite";

export default defineConfig({
  // Decart's SDK loads a frame-metadata worker by a URL relative to its
  // package files. Vite's dependency pre-bundler moves the SDK entry into
  // .vite/deps but does not copy that sibling worker, leaving realtime
  // video decoding without the worker in dev mode.
  optimizeDeps: {
    exclude: ["@decartai/sdk"],
  },
  server: {
    proxy: {
      "/api": "http://127.0.0.1:8787",
    },
  },
});
