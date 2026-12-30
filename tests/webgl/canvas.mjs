import assert from "node:assert/strict";

// Exercise the published bridge on a real canvas independently of the
// showcase. The mock MemoryView may only be copied during the call.
export async function checkCanvas(browser) {
    const page = await browser.newPage({ deviceScaleFactor: 1 });
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    try {
        await page.route("**/canvas-probe.html", route => route.fulfill({
            contentType: "text/html",
            body: '<canvas id="probe" style="width:513px;height:127px"></canvas>'
        }));
        await page.goto("http://127.0.0.1:8113/canvas-probe.html#100%");
        const result = await page.evaluate(async () => {
            const host = await import("./zf.js");
            const canvas = document.querySelector("#probe");
            window.zfExports = { OnResize() {}, OnSafeArea() {}, OnPageHide() {} };
            host.init("probe");
            const ctx = canvas.getContext("2d");
            const { width, height } = canvas;
            const stride = 4 * width;
            const expected = new Uint8Array(height * stride);
            let checks = 0;

            function view(source) {
                return { copyTo(bytes) {
                    if (bytes.length !== source.length) throw new Error("Unexpected transfer size");
                    bytes.set(source);
                    source = null;
                } };
            }

            // Alternate overlapping transfers and the bottom-right corner.
            for (let i = 0; i < 120; i++) {
                const full = i % 30 === 0;
                const band = i % 3 === 1;
                const w = full ? width : band ? 205 : 3 + i % 7;
                const h = full ? height : band ? 23 : 64 + i % 29;
                const x = i % 5 === 0 ? width - w : (i * 43) % (width - w + 1);
                const y = i % 5 === 0 ? height - h : (i * 17) % (height - h + 1);
                const tile = new Uint8Array(w * h * 4);
                for (let row = 0; row < h; row++) {
                    const start = row * w * 4;
                    for (let col = 0; col < w; col++) {
                        const at = start + col * 4;
                        tile[at] = i;
                        tile[at + 1] = row;
                        tile[at + 2] = col;
                        tile[at + 3] = 255;
                    }
                    expected.set(tile.subarray(start, start + w * 4), (row + y) * stride + x * 4);
                }
                if (full) host.present(view(tile), width, height);
                else if (band) {
                    // Poison the padding so a missing clip cannot pass unnoticed.
                    const rows = new Uint8Array(h * stride).fill(192);
                    for (let row = 0; row < h; row++)
                        rows.set(tile.subarray(row * w * 4, (row + 1) * w * 4), row * stride + x * 4);
                    host.presentBand(view(rows), x, y, w, h);
                } else host.presentTile(view(tile), x, y, w, h);

                const actual = ctx.getImageData(0, 0, width, height).data;
                for (let j = 0; j < actual.length; j++) {
                    if (actual[j] !== expected[j]) throw new Error(`Frame ${i}, byte ${j} differs`);
                }
                checks++;
            }
            return { width, height, checks, route: host.initialRoute() };
        });
        assert.deepEqual(result, { width: 513, height: 127, checks: 120, route: "100%" });
        assert.deepEqual(errors, []);
        console.log("Canvas 2D", result);
    } finally {
        await page.close();
    }
}
