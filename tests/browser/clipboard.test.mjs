import assert from "node:assert/strict";
import test from "node:test";

globalThis.window = { matchMedia: () => ({ matches: false }) };
globalThis.location = { hash: "" };
const { writeClipboard } = await import("../../src/ZeppelinForms.Browser/zf.js");

test("copy tolerates a missing API and both kinds of permission failure", async () => {
    for (const clipboard of [
        undefined,
        {},
        { writeText() { throw new Error("denied"); } },
        { async writeText() { throw new Error("denied"); } }
    ]) {
        Object.defineProperty(globalThis, "navigator", { value: { clipboard }, configurable: true });
        await writeClipboard("abc");
    }
});

test("copy passes Unicode text to the system clipboard once", async () => {
    const writes = [];
    const clipboard = { async writeText(text) { writes.push(text); } };
    Object.defineProperty(globalThis, "navigator", { value: { clipboard }, configurable: true });
    await writeClipboard("αβ🚀");
    assert.deepEqual(writes, ["αβ🚀"]);
});
