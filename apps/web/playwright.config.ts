import { defineConfig, devices } from '@playwright/test';

const DEV_SERVER_URL = 'http://localhost:4200';
const DEV_SERVER_TIMEOUT_MS = 120_000;
const CI_RETRY_COUNT = 2;
const LOCAL_RETRY_COUNT = 0;

const isCi = Boolean(process.env['CI']);

export default defineConfig({
	testDir: './e2e',
	fullyParallel: true,
	forbidOnly: isCi,
	retries: isCi ? CI_RETRY_COUNT : LOCAL_RETRY_COUNT,
	reporter: isCi ? [['list'], ['html', { open: 'never' }]] : 'list',
	use: {
		baseURL: DEV_SERVER_URL,
		reducedMotion: 'reduce',
		screenshot: 'only-on-failure',
		trace: 'on-first-retry',
	},
	projects: [
		{
			name: 'chromium',
			use: { ...devices['Desktop Chrome'] },
		},
		{
			name: 'firefox',
			use: { ...devices['Desktop Firefox'] },
		},
		{
			name: 'webkit',
			use: { ...devices['Desktop Safari'] },
		},
		{
			name: 'mobile-chrome',
			use: { ...devices['Pixel 7'] },
		},
	],
	webServer: {
		command: 'npm start',
		url: DEV_SERVER_URL,
		reuseExistingServer: !isCi,
		timeout: DEV_SERVER_TIMEOUT_MS,
	},
});
