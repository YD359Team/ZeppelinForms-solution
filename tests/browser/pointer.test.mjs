import assert from "node:assert/strict";
import test from "node:test";

test("canvas preserves pen samples, mouse chords and one terminal event per capture", async () => {
    const calls = [];
    let reads = 0;
    class Element extends EventTarget {
        style = {};
        hasAttribute() { return false; }
        setAttribute() {}
        setPointerCapture() {}
        focus() {}
        getContext() { return {}; }
        getBoundingClientRect() {
            reads++;
            return { left: 10, top: 5, width: 400, height: 200 };
        }
    }
    const canvas = new Element();
    globalThis.window = Object.assign(new EventTarget(), { matchMedia: () => new EventTarget() });
    globalThis.location = { hash: "" };
    globalThis.history = { replaceState() {} };
    globalThis.ResizeObserver = class { observe() {} };
    globalThis.getComputedStyle = () => ({});
    globalThis.document = Object.assign(new EventTarget(), {
        body: { appendChild() {} },
        getElementById: () => canvas,
        createElement: () => new Element()
    });
    globalThis.zfExports = {
        OnResize() {}, OnSafeArea() {},
        OnPointerDown(x, y, id, kind, button) { calls.push(["down", id, button]); },
        OnPointerUp(x, y, id, kind, button) { calls.push(["up", id, button]); },
        OnPointerMove(x, y, id, kind, pressure) { calls.push(["move", id, x, y, pressure]); },
        OnPointerCancel(id) { calls.push(["cancel", id]); }
    };

    const host = await import("../../src/ZeppelinForms.Browser/zf.js");
    host.init("canvas");
    function send(name, data = {}) {
        canvas.dispatchEvent(Object.assign(new Event(name), {
            pointerId: 1, pointerType: "mouse", clientX: 20, clientY: 15,
            button: 0, buttons: 1, pressure: 0.5
        }, data));
    }
    globalThis.zfExports.OnWheel = (x, y, dy, dx) => calls.push([dy, dx]);
    for (let i = 0; i < 10; i++)
        send("wheel", { deltaMode: 0, deltaX: -0.5, deltaY: 0.4 });
    assert.equal(calls.reduce((sum, [dy]) => sum + dy, 0), 4);
    assert.equal(calls.reduce((sum, [, dx]) => sum + dx, 0), -5);
    calls.length = 0;
    send("pointerdown");
    send("pointermove", { button: 2, buttons: 3 });
    send("pointermove", { button: 2, buttons: 1 });
    send("pointermove", { button: -1 });
    send("pointerup", { buttons: 0 });
    send("lostpointercapture");
    assert.deepEqual(calls.splice(0), [
        ["down", 1, 0], ["down", 1, 2], ["up", 1, 2], ["move", 1, 10, 10, 0.5], ["up", 1, 0]
    ]);

    const pen = { pointerType: "pen", pointerId: 9 };
    send("pointerdown", pen);
    reads = 0;
    send("pointermove", { ...pen, getCoalescedEvents: () => [
        { ...pen, clientX: 12, clientY: 8, pressure: 0.25 },
        { ...pen, clientX: 18, clientY: 7, pressure: 0.75 }
    ] });
    assert.equal(reads, 1);
    send("lostpointercapture", pen);
    send("pointercancel", pen);
    send("pointerup", pen);
    assert.deepEqual(calls.splice(0), [
        ["down", 9, 0], ["move", 9, 2, 3, 0.25], ["move", 9, 8, 2, 0.75], ["cancel", 9]
    ]);

    send("pointerdown", { button: 1, buttons: 4 });
    window.dispatchEvent(new Event("blur"));
    send("pointerup", { button: 1, buttons: 0 });
    assert.deepEqual(calls, [["down", 1, 1], ["cancel", 1]]);
});
