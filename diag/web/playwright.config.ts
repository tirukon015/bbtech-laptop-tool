import { defineConfig, devices } from "@playwright/test";

const secret = "e2e-secret-e2e-secret-e2e-secret-0001";
/** Made-up inspector "BBE-0001" with the password "inspect-this-mac". */
export const USERS = JSON.stringify([{ id: "BBE-0001", name: "Inspector One", hash: "scrypt$32768$8$1$AAAAAAAAAAAAAAAAAAAAAA$z1D5675MwFm7_PdjQxLI-t8__TLC6L__NSdKVvEvHe4" }]);
const camera = ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream", "--autoplay-policy=no-user-gesture-required"];

export default defineConfig({
  testDir: "tests/e2e", timeout: 30_000, fullyParallel: false, workers: 1, retries: 0, reporter: [["list"]], outputDir: "test-results",
  use: { baseURL: "http://localhost:3100", trace: "retain-on-failure", screenshot: "only-on-failure" },
  projects: [
    { name: "chromium", use: { ...devices["Desktop Chrome"], userAgent: undefined, permissions: ["camera", "microphone"], launchOptions: { args: camera } } },
    { name: "webkit", use: { ...devices["Desktop Safari"] } },
  ],
  webServer: [
    { command: "node tests/fixtures/mock-itms.mjs 3199", port: 3199, reuseExistingServer: false },
    { command: "npm run start", url: "http://localhost:3100/api/health", reuseExistingServer: false, env: { SESSION_SECRET: secret, DIAG_USERS: USERS, ITMS_BASE_URL: "http://127.0.0.1:3199", ITMS_API_KEY: "test-key-not-a-secret", ITMS_ENVIRONMENT: "test", DIAG_INSECURE_COOKIE: "local-test-only", AGENT_FILE: "tests/fixtures/macbook-pro-m1.json" } },
  ],
});
