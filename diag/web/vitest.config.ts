import { defineConfig } from "vitest/config";
const path = (p: string) => new URL(p, import.meta.url).pathname;
export default defineConfig({
  resolve: { alias: { "@": path("./src"), "server-only": path("./tests/fixtures/empty.ts") } },
  test: { include: ["tests/unit/**/*.test.ts"], environment: "node" },
});
