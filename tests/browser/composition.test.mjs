import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";

const modulePath = new URL("../../src/ZeppelinForms.Browser/zf.js", import.meta.url);

test("the WASM example uses the current browser module", async () => {
    const sample = new URL("../../examples/ZF Wasm/wwwroot/zf.js", import.meta.url);
    assert.equal(await readFile(sample, "utf8"), await readFile(modulePath, "utf8"));
});

test("blur cancels a preview and ignores late composition events", async () => {
    const calls = [];
    let textarea;
    class Element extends EventTarget {
        style = {};
        hasAttribute() { return false; }
        setAttribute() {}
        focus() { document.activeElement = this; }
        getBoundingClientRect() { return { left: 0, top: 0, width: 100, height: 50 }; }
        getContext() { return { createImageData() {} }; }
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
        createElement(tag) {
            const element = new Element();
            if (tag === "textarea") textarea = element;
            return element;
        }
    });
    globalThis.zfExports = {
        OnResize() {},
        OnSafeArea() {},
        OnCompositionStart() { calls.push("start"); },
        OnCompositionUpdate(text, cursor) { calls.push(["update", text, cursor]); },
        OnCompositionCommit(text) { calls.push(["commit", text]); },
        OnFocusLost() { calls.push("blur"); },
        OnTextInput(text) { calls.push(["input", text]); }
    };

    const host = await import(modulePath);
    host.init("canvas");
    host.setTextInputArea(0, 0, 1, 16);
    const send = (name, args = {}) => textarea.dispatchEvent(Object.assign(new Event(name), args));
    send("compositionstart");
    send("compositionupdate", { data: "に" });
    textarea.value = "に";
    send("blur", { relatedTarget: null });
    assert.equal(textarea.value, "");
    send("compositionupdate", { data: "にほ" });
    send("compositionend", { data: "日本" });
    send("beforeinput", { inputType: "insertText", data: "a" });
    assert.deepEqual(calls, ["start", ["update", "に", 1], ["commit", ""], "blur", ["input", "a"]]);

    calls.length = 0;
    Object.assign(globalThis.zfExports, {
        OnPaste(text) { calls.push(["paste", text]); },
        OnKeyDown(code, key, mods) { calls.push(["down", code, mods]); },
        OnKeyUp(code, mods) { calls.push(["up", code, mods]); }
    });
    const paste = Object.assign(new Event("paste", { cancelable: true }), {
        clipboardData: { getData: type => type === "text/plain" ? "a\nb" : "" }
    });
    textarea.dispatchEvent(paste);
    assert.ok(paste.defaultPrevented);
    send("beforeinput", { inputType: "insertFromPaste", data: "🚀" });
    assert.deepEqual(calls, [["paste", "a\nb"], ["paste", "🚀"]]);
    for (const [inputType, code] of [
        ["historyUndo", "KeyZ"], ["historyRedo", "KeyY"],
        ["deleteWordBackward", "Backspace"], ["deleteWordForward", "Delete"]
    ]) {
        calls.length = 0;
        send("beforeinput", { inputType });
        assert.deepEqual(calls, [["down", code, 2], ["up", code, 2]]);
    }

    calls.length = 0;
    send("compositionstart");
    send("compositionend", { data: "東京" });
    send("compositionend", { data: "東京" });
    send("compositionstart");
    send("blur", { relatedTarget: canvas });
    assert.deepEqual(calls, ["start", ["commit", "東京"], "start", ["commit", ""]]);
});
