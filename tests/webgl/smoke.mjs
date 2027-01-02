import { checkCanvas } from "./canvas.mjs";
import { chromium } from "playwright-core";
import assert from "node:assert/strict";

const browser = await chromium.launch({ channel: "chrome", args: [
    "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--enable-webgl"
] });
async function waitForStartup(page) {
    await page.waitForFunction(() => !document.querySelector("#startup") ||
        document.querySelector("#startup button:not([hidden])"), undefined, { timeout: 35000 });
    assert.equal(await page.locator("#startup").count(), 0, "Showcase initialization failed");
}

try {
    await checkCanvas(browser);
    for (const gpu of [false, true]) {
        const page = await browser.newPage({ viewport: { width: 900, height: 640 } });
        const errors = [];
        page.on("pageerror", e => { errors.push(e.message); console.error(e); });
        page.on("console", m => console.log(m.text().slice(0, 900)));
        await page.addInitScript(() => {
            window.draws = { raster: 0, gpu: 0 };
            for (const [type, method, key] of [
                [CanvasRenderingContext2D, "putImageData", "raster"],
                [WebGL2RenderingContext, "drawElements", "gpu"]
            ]) {
                const original = type.prototype[method];
                type.prototype[method] = function (...args) {
                    const result = original.apply(this, args);
                    if (this.canvas.id === "zf-canvas") window.draws[key]++;
                    return result;
                };
            }
        });
        await page.goto("http://127.0.0.1:8113/" + (gpu ? "?webgl2" : ""));
        await waitForStartup(page);
        await page.waitForFunction(k => window.draws[k] > 0, gpu ? "gpu" : "raster");
        // Exercise the real waveform, texture, profiler and static layer on both backends.
        const query = gpu ? "?webgl2&page=Drawing%20canvas" : "?page=Drawing%20canvas";
        await page.goto("http://127.0.0.1:8113/" + query);
        await waitForStartup(page);
        await page.locator('#zf-a11y [aria-label="Reset view"]').first().waitFor({ state: "attached" });
        const key = gpu ? "gpu" : "raster";
        await page.waitForFunction(k => window.draws[k] > 0, key, { timeout: 35000 });
        const count = await page.evaluate(k => window.draws[k], key);
        await page.setViewportSize({ width: 1040, height: 680 });
        await page.waitForFunction(([k, before]) => window.draws[k] > before, [key, count]);
        if (gpu) {
            const before = await page.evaluate(() => {
                const canvas = document.querySelector("#zf-canvas");
                const gl = canvas.getContext("webgl2");
                const ext = gl.getExtension("WEBGL_lose_context");
                if (!ext) throw new Error("Missing context loss extension");
                canvas.addEventListener("webglcontextlost", () => {
                    window.lost = true;
                    setTimeout(() => ext.restoreContext(), 150);
                }, { once: true });
                canvas.addEventListener("webglcontextrestored", () => { window.restored = true; }, { once: true });
                ext.loseContext();
                return window.draws.gpu;
            });
            await page.waitForFunction(n => window.lost && window.restored && window.draws.gpu > n, before);
        }
        await page.waitForTimeout(500);
        const counts = await page.evaluate(() => window.draws);
        console.log(key, counts);
        assert.equal(counts[gpu ? "raster" : "gpu"], 0);
        assert.deepEqual(errors, []);
        await page.close();
    }
} finally {
    await browser.close();
}
