// Run with node tools/bench-frame-copy.mjs. Only measures the JS byte
// transfers, excluding .NET interop, rasterization and canvas presentation.
import assert from "node:assert/strict";
import { performance } from "node:perf_hooks";

for (const [width, height] of [[1280, 720], [1920, 1080], [3840, 2160]]) {
    const source = new Uint8Array(width * height * 4).fill(127);
    const data = new Uint8ClampedArray(source.length);
    const bytes = new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
    const band = source.subarray(0, 64 * width * 4);
    const runs = [
        { name: "slice + set", copy: () => data.set(source.slice()), times: [] },
        { name: "shared view", copy: () => bytes.set(source), times: [] },
        { name: "64 rows", copy: () => bytes.subarray(0, band.length).set(band), times: [] }
    ];
    for (let i = 0; i < 36; i++) {
        source[i] = i;
        for (const run of runs.reverse()) {
            data[i] = 255;
            const start = performance.now();
            run.copy();
            const elapsed = performance.now() - start;
            assert.equal(data[i], i);
            if (i >= 5) run.times.push(elapsed);
        }
    }
    for (const { name, times } of runs) {
        times.sort((a, b) => a - b);
        console.log(`${width}x${height} ${name}: median ${times[15].toFixed(3)} ms`);
    }
}
