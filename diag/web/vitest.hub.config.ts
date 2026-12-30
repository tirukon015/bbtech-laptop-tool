import base from "./vitest.config.ts";
export default { ...base, test: { include: ["tests/hub/**/*.test.ts"], environment: "node" } };
