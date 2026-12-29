// From website/: npm run build && node --test scripts/test-guide.mjs
// Set PLAYWRIGHT_CHANNEL=chrome to use a locally installed browser.
import assert from 'node:assert/strict';
import test from 'node:test';
import { chromium } from 'playwright';
import { preview } from 'vite';

for (const base of ['/PathPilot/', '/']) {
  test(`Guide links, history and reload at ${base}`, async (t) => {
    const server = await preview({ base, preview: { host: '127.0.0.1', port: 0 } });
    t.after(() => server.close());
    const browser = await chromium.launch({ channel: process.env.PLAYWRIGHT_CHANNEL || undefined });
    t.after(() => browser.close());

    const home = `http://127.0.0.1:${server.httpServer.address().port}${base}`;
    const guide = base === '/' ? `${home}guide` : `${home}#/guide`;
    const page = await browser.newPage();
    await page.route('https://fonts.**', (route) => route.abort());
    await page.goto(guide);
    const links = page.locator('aside nav a');
    await links.first().waitFor();
    const count = await links.count();
    assert.ok(count > 0);

    const checkSection = async (index) => {
      await page.waitForFunction((i) => {
        const section = document.querySelectorAll('main section')[i];
        if (!section || !document.querySelector('aside nav')) return false;
        const heading = section.querySelector('h2').getBoundingClientRect();
        return section.id === location.hash.slice(1) &&
          heading.top >= document.querySelector('header').getBoundingClientRect().bottom &&
          heading.bottom <= innerHeight;
      }, index, { timeout: 4000 });
    };

    for (let i = 0; i < count; i++) {
      const link = links.nth(i);
      const target = new URL(await link.getAttribute('href'), guide).href;
      await link.click();
      await page.waitForURL(target);
      assert.ok(page.url().startsWith(guide), `Left guide at ${page.url()}`);
      await checkSection(i);
    }

    await page.getByRole('button', { name: 'PathPilot', exact: true }).click();
    await page.waitForURL(home);
    await links.first().waitFor({ state: 'detached' });
    await page.goBack();
    await checkSection(count - 1);
    await page.reload();
    await checkSection(count - 1);
  });
}
