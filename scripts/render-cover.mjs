// Renders docs/kepek/borito.html to borito.png (README cover). Needs Playwright.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const { chromium } = createRequire(import.meta.url)('playwright');
const file = (name) => new URL(`../docs/kepek/${name}`, import.meta.url);
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1600, height: 800 }, deviceScaleFactor: 2 });
await page.goto(file('borito.html').href);
await page.waitForSelector('body[data-ready]');
await page.screenshot({ path: fileURLToPath(file('borito.png')) });
await browser.close();
