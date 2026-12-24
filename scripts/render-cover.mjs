// Renders the pictures of the README and the presentation sheet from their HTML sources. Needs Playwright.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const { chromium } = createRequire(import.meta.url)('playwright');
const path = (name) => new URL(`../docs/${name}`, import.meta.url);
const browser = await chromium.launch();
for (const [source, target, width, height] of [
  ['kepek/borito.html', 'kepek/borito.png', 1600, 800],
  ['kepek/utvonal.html', 'kepek/utvonal.png', 1600, 470],
  ['kepek/gomb.html', 'kepek/gomb.png', 400, 64],
  ['bemutato/folyamat.html', 'bemutato/EfMailAgent-folyamat.png', 1920, 1080],
]) {
  const page = await browser.newPage({ viewport: { width, height }, deviceScaleFactor: 2 });
  await page.goto(path(source).href);
  await page.waitForSelector('body[data-ready]');
  await page.screenshot({ path: fileURLToPath(path(target)) });
  await page.close();
}
await browser.close();
