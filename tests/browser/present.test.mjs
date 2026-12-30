import assert from "node:assert/strict";
import test from "node:test";

test("present writes into the same canvas buffer until its size changes", async () => {
    const frames = [];
    const clips = [];
    const sizes = [];
    const context = {
        createImageData(width, height) {
            const data = new Uint8ClampedArray(new ArrayBuffer(width * height * 4 + 8), 4, width * height * 4);
            return { width, height, data };
        },
        putImageData(frame, x, y, ...clip) {
            clips.push(clip);
            assert.deepEqual([x, y], [0, 0]);
            frames.push(frame);
        }
    };
    class Element extends EventTarget {
        style = {};
        hasAttribute() { return false; }
        setAttribute() {}
        focus() { document.activeElement = this; }
        getBoundingClientRect() { return { left: 0, top: 0, width: 100, height: 50 }; }
        getContext() { return context; }
    }
    const canvas = new Element();
    globalThis.window = Object.assign(new EventTarget(), { matchMedia: () => new EventTarget() });
    globalThis.location = { hash: "#100%" };
    globalThis.history = { replaceState() {} };
    globalThis.ResizeObserver = class { observe() {} };
    globalThis.getComputedStyle = () => ({});
    globalThis.document = Object.assign(new EventTarget(), {
        body: { appendChild() {} },
        getElementById: () => canvas,
        createElement(tag) {
            const element = new Element();
            return element;
        }
    });
    globalThis.zfExports = {
        OnResize(...args) { sizes.push(args); },
        OnSafeArea() {},
    };

    const host = await import("../../src/ZeppelinForms.Browser/zf.js");
    assert.equal(host.initialRoute(), "100%");
    location.hash = "#hello%20world";
    const encoded = await import("../../src/ZeppelinForms.Browser/zf.js?encoded");
    assert.equal(encoded.initialRoute(), "hello world");
    host.init("canvas");
    const views = [];
    function render(width, height, value) {
        host.present({
            copyTo(bytes) {
                assert.ok(bytes instanceof Uint8Array);
                assert.equal(bytes.length, width * height * 4);
                views.push(bytes);
                bytes.fill(value);
            }
        }, width, height);
        assert.equal(frames.length, clips.length);
        const data = frames.at(-1).data;
        assert.equal(data.buffer, views.at(-1).buffer);
        assert.ok(data.every(byte => byte === value));
    }

    render(100, 50, 255);
    render(100, 50, 42);
    assert.equal(views[0], views[1]);
    render(50, 100, 17);
    assert.notEqual(views[1], views[2]);
    assert.deepEqual([frames[2].width, frames[2].height], [50, 100]);
    assert.equal(frames[0].data[0], 42);

    host.presentBand({
        copyTo(bytes) {
            assert.equal(bytes.length, 2 * 50 * 4);
            bytes.fill(81);
        }
    }, 7, 98, 11, 2);
    assert.equal(frames[2], frames[3]);
    assert.deepEqual(clips[3], [7, 98, 11, 2]);
    assert.equal(frames[3].data[98 * 50 * 4 - 1], 17);
    assert.equal(frames[3].data[98 * 50 * 4], 81);
    assert.equal(frames[3].data.at(-1), 81);

    let previous;
    const rows = { copyTo(bytes) { previous = bytes; } };
    host.presentBand(rows, 7, 98, 11, 2);
    const first = previous;
    host.presentBand(rows, 0, 98, 1, 2);
    assert.equal(previous, first);
    host.presentBand(rows, 0, 97, 1, 2);
    assert.equal(previous.byteOffset, first.byteOffset - 50 * 4);
    host.presentBand(rows, 0, 97, 1, 1);
    assert.equal(previous.length, 50 * 4);
    render(50, 101, 19);
    host.presentBand(rows, 0, 97, 1, 1);
    assert.equal(previous.buffer, views.at(-1).buffer);

    // Zoom can change CSS layout without changing the backing dimensions.
    window.devicePixelRatio = 2;
    canvas.getBoundingClientRect = () => ({ width: 50, height: 25, left: 0, top: 0 });
    window.dispatchEvent(new Event("resize"));
    window.dispatchEvent(new Event("resize"));
    assert.deepEqual(sizes, [[100, 50, 1], [100, 50, 2]]);
    render(100, 50, 64);
    assert.deepEqual(clips.at(-1), []);
});
