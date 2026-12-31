// The module is registered by the page loader through setModuleImports under
// the name "zf". Calls back into .NET go through globalThis.zfExports — the page
// loader sets it before dotnet.run().

let canvas = null;
let ctx = null;
let imageData = null;
let imageBytes = null;
let bandBytes = null;
let tileData = null;
let tileBytes = null;

function allocateFrame(width, height) {
    bandBytes = null;
    imageData = ctx.createImageData(width, height);
    // MemoryView<byte>.copyTo needs a Uint8Array. Share the clamped canvas
    // storage and keep only this JS view, never the temporary WASM span.
    const data = imageData.data;
    imageBytes = new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
}
let frameRequested = false;
let drainScheduled = false;

function zf() {
    if (!globalThis.zfExports) {
        throw new Error("zfExports is not set: the page loader must put the exports of ZeppelinForms.Browser there");
    }
    return globalThis.zfExports;
}

// Shift=1, Control=2, Alt=4 — matches ZeppelinForms.Input.Keyboard.KeyModifiers
function modifiers(e) {
    return (e.shiftKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.altKey ? 4 : 0);
}

// How many pixels one wheel unit is worth. deltaMode: 0 — pixels, 1 — lines,
// 2 — pages. Chrome and Safari report pixels (about 100 per notch), Firefox
// reports lines (3 per notch). The form counts Win32 units, 120 per notch, and
// deltas used to be passed on as they were: in Firefox scrolling went about
// forty times slower. 40 pixels per line makes Firefox's 3 lines exactly 120
const WHEEL_LINE = 40;

function wheelScale(e) {
    if (e.deltaMode === 1) return WHEEL_LINE;
    if (e.deltaMode === 2) return canvas.clientHeight || 800;
    return 1;
}

const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)");

export function prefersReducedMotion() {
    return reducedMotion.matches;
}

const darkScheme = window.matchMedia("(prefers-color-scheme: dark)");

const forcedColors = window.matchMedia("(forced-colors: active)");

export function forcedColorsActive() {
    return forcedColors.matches;
}

// The CSS system colors of forced-colors mode, in the order of HighContrastPalette,
// each as computed — "rgb(r, g, b)" — and joined with "|"
export function systemColors() {
    const names = ["Canvas", "CanvasText", "ButtonFace", "ButtonText",
        "Highlight", "HighlightText", "GrayText", "LinkText"];

    const probe = document.createElement("span");
    probe.style.display = "none";
    document.body.appendChild(probe);

    const colors = names.map(name => {
        probe.style.color = name;
        return getComputedStyle(probe).color;
    });

    probe.remove();
    return colors.join("|");
}

// The size of text the user asked the browser for — its "Font size" setting — as a
// multiplier of the standard 16px. Read from the "medium" keyword, which the page's
// own CSS doesn't touch, unlike the root element's size. The probe is one em wide:
// a ResizeObserver on it tells of a change of the setting on the fly (see init)
let textSizeProbe = null;

function textProbe() {
    if (!textSizeProbe) {
        textSizeProbe = document.createElement("div");
        textSizeProbe.setAttribute("aria-hidden", "true");
        Object.assign(textSizeProbe.style, {
            position: "absolute", left: "-1000px", top: "0", width: "1em", height: "0",
            fontSize: "medium", visibility: "hidden", pointerEvents: "none",
        });
        document.body.appendChild(textSizeProbe);
    }

    return textSizeProbe;
}

export function textScale() {
    const size = parseFloat(getComputedStyle(textProbe()).fontSize);
    return size > 0 ? size / 16 : 1;
}

export function prefersDarkColorScheme() {
    return darkScheme.matches;
}

// The CSS system color AccentColor, computed on a probe element. Firefox and
// Safari give the system accent; where the keyword is unknown the answer is an
// empty string, and the theme keeps its own accent
export function systemAccentColor() {
    if (!globalThis.CSS || !CSS.supports("color", "AccentColor")) {
        return "";
    }

    const probe = document.createElement("span");
    probe.style.color = "AccentColor";
    probe.style.display = "none";

    document.body.appendChild(probe);
    const color = getComputedStyle(probe).color;
    probe.remove();

    return color;
}

// ==== the ARIA mirror ====
//
// The accessibility tree as transparent DOM over the canvas: one element per node,
// with its role and aria-* attributes, placed where the node is drawn — touch
// exploration finds elements by position. The canvas keeps the keyboard focus and
// points at the focused node with aria-activedescendant; the mirror is owned by it
// through aria-owns, which is what makes that reference valid.
//
// The tree comes as a snapshot; nodes are kept by id and only what changed is
// touched, so a screen reader's place in the tree survives updates.

let mirror = null;
let livePolite = null;
let liveAssertive = null;
const mirrorNodes = new Map();

function ensureMirror() {
    if (mirror) return;

    mirror = document.createElement("div");
    mirror.id = "zf-a11y";

    // over the canvas, invisible and transparent to the pointer: the canvas
    // gets every click, the mirror is for screen readers only
    Object.assign(mirror.style, {
        position: "fixed",
        pointerEvents: "none",
        color: "transparent",
        overflow: "hidden",
        zIndex: "0",
    });

    livePolite = liveRegion("polite", "status");
    liveAssertive = liveRegion("assertive", "alert");

    document.body.appendChild(mirror);
    document.body.appendChild(livePolite);
    document.body.appendChild(liveAssertive);

    canvas.setAttribute("role", "application");
    canvas.setAttribute("aria-owns", mirror.id);

    placeMirror();
    window.addEventListener("scroll", placeMirror, { passive: true });
}

function liveRegion(politeness, role) {
    const region = document.createElement("div");
    region.setAttribute("aria-live", politeness);
    region.setAttribute("role", role);
    region.setAttribute("aria-atomic", "true");

    // visually hidden in the usual way: a live region needs no place
    Object.assign(region.style, {
        position: "fixed", width: "1px", height: "1px", overflow: "hidden",
        clipPath: "inset(50%)", whiteSpace: "nowrap", left: "0", top: "0",
    });

    return region;
}

function placeMirror() {
    if (!mirror) return;

    const rect = canvas.getBoundingClientRect();
    mirror.style.left = rect.left + "px";
    mirror.style.top = rect.top + "px";
    mirror.style.width = rect.width + "px";
    mirror.style.height = rect.height + "px";
}

export function updateAccessibilityTree(json) {
    ensureMirror();
    placeMirror();

    const tree = JSON.parse(json);
    const seen = new Set();

    canvas.setAttribute("aria-label", tree.label || document.title);

    tree.windows.forEach((win, index) => {
        const el = mirrorNode(win.id, seen);

        setRole(el, win.dialog ? "dialog" : "group");
        setManaged(el, {
            "aria-label": win.label || null,
            "aria-modal": win.dialog ? "true" : null,
            "aria-hidden": win.hidden ? "true" : null,
        });
        place(el, win);
        attach(mirror, el, index);
        children(el, win.children, seen);
    });

    // nodes gone from the tree leave the DOM
    for (const [id, el] of mirrorNodes) {
        if (!seen.has(id)) {
            el.remove();
            mirrorNodes.delete(id);
        }
    }

    // the keyboard's place: a screen reader announces it as the focus
    if (tree.focus && mirrorNodes.has(tree.focus)) {
        canvas.setAttribute("aria-activedescendant", tree.focus);
    } else {
        canvas.removeAttribute("aria-activedescendant");
    }
}

function children(parent, nodes, seen) {
    nodes.forEach((node, index) => {
        const el = mirrorNode(node.id, seen);

        setRole(el, node.role || null);

        const attrs = Object.assign({}, node.attrs, { "aria-label": node.label || null });
        setManaged(el, attrs);
        place(el, node);
        attach(parent, el, index);

        // text content only where the node has no children: it is the text of
        // static text, or the value of a field — never mixed with child nodes
        if (node.children.length === 0) {
            const text = node.text || "";
            if (el.textContent !== text) el.textContent = text;
        } else {
            if (el.firstChild && el.firstChild.nodeType === Node.TEXT_NODE) el.firstChild.remove();
            children(el, node.children, seen);
        }
    });

    // children past the new count are either moved elsewhere or gone
    const elements = Array.from(parent.children);
    for (let i = nodes.length; i < elements.length; i++) {
        if (!seen.has(elements[i].id)) elements[i].remove();
    }
}

function mirrorNode(id, seen) {
    seen.add(id);

    let el = mirrorNodes.get(id);
    if (el) return el;

    el = document.createElement("div");
    el.id = id;
    el.style.position = "absolute";
    el.style.overflow = "hidden";

    // a screen reader acting on the node: a double tap, a click from the virtual
    // cursor, focus moved by touch exploration
    el.addEventListener("click", e => {
        e.stopPropagation();
        zf().OnAccessibilityAction(id, "click");
    });
    el.addEventListener("focus", () => {
        zf().OnAccessibilityAction(id, "focus");
        canvas.focus();
    });

    mirrorNodes.set(id, el);
    return el;
}

function setRole(el, role) {
    if (role) {
        if (el.getAttribute("role") !== role) el.setAttribute("role", role);
    } else if (el.hasAttribute("role")) {
        el.removeAttribute("role");
    }
}

// set the attributes given, remove the ones set before and not given now
function setManaged(el, attrs) {
    const previous = el._zfAttrs || new Set();
    const current = new Set();

    for (const [name, value] of Object.entries(attrs)) {
        if (value === null || value === undefined) continue;

        current.add(name);
        if (el.getAttribute(name) !== value) el.setAttribute(name, value);
    }

    for (const name of previous) {
        if (!current.has(name)) el.removeAttribute(name);
    }

    el._zfAttrs = current;
}

function place(el, node) {
    el.style.left = node.x + "px";
    el.style.top = node.y + "px";
    el.style.width = node.w + "px";
    el.style.height = node.h + "px";
}

function attach(parent, el, index) {
    if (parent.children[index] !== el) {
        parent.insertBefore(el, parent.children[index] || null);
    }
}

// the same text twice is still announced twice: the region is emptied first,
// and filled in the next task — a change, not a repetition, is what is read
export function announce(text, assertive) {
    ensureMirror();

    const region = assertive ? liveAssertive : livePolite;
    region.textContent = "";
    setTimeout(() => { region.textContent = text; }, 50);
}

export function init(canvasId, webGl = false) {
    canvas = document.getElementById(canvasId);
    if (!canvas) {
        throw new Error(`canvas #${canvasId} was not found`);
    }

    // alpha: false — the frame is always opaque, and the browser doesn't spend
    // a pass blending the canvas with the page
    if (webGl) {
        webGlLost = false;
        canvas.addEventListener("webglcontextlost", event => {
            event.preventDefault();
            webGlLost = true;
            zf().OnWebGlLost();
        });
        canvas.addEventListener("webglcontextrestored", () => {
            if (!webGlLost) return;
            webGlLost = false;
            canvasScale = 0;
            resize();
        });
    } else {
        ctx = canvas.getContext("2d", { alpha: false });
    }

    // without tabIndex the canvas doesn't get focus, and so no keyboard events
    if (!canvas.hasAttribute("tabindex")) {
        canvas.tabIndex = 0;
    }
    canvas.style.outline = "none";
    canvas.focus();

    // without this the browser keeps scrolling and pinching for itself: the very
    // first finger movement goes to it, and we get pointercancel
    canvas.style.touchAction = "none";

    // 0 — mouse, 1 — touch, 2 — pen
    function pointerKind(e) {
        if (e.pointerType === "touch") return 1;
        if (e.pointerType === "pen") return 2;
        return 0;
    }

    // Coordinates are CSS pixels. Read layout once for a whole pen packet.
    const activePointers = new Set();
    function move(e, rect) {
        zf().OnPointerMove(e.clientX - rect.left, e.clientY - rect.top,
            e.pointerId, pointerKind(e), e.pressure, e.timeStamp, modifiers(e));
    }

    function button(e, down, rect) {
        const api = zf();
        const send = down ? api.OnPointerDown : api.OnPointerUp;
        send.call(api, e.clientX - rect.left, e.clientY - rect.top,
            e.pointerId, pointerKind(e), e.button, e.pressure, e.timeStamp, modifiers(e));
    }

    canvas.addEventListener("pointermove", e => {
        const rect = canvas.getBoundingClientRect();
        // Pointer Events report intermediate mouse button changes as moves.
        // A right click can cancel a stroke while the left button stays down.
        if (e.pointerType === "mouse" && activePointers.has(e.pointerId) &&
            e.button >= 0 && e.button <= 2) {
            const mask = e.button === 1 ? 4 : e.button === 2 ? 2 : 1;
            button(e, (e.buttons & mask) !== 0, rect);
            return;
        }

        if (e.pointerType === "pen" && activePointers.has(e.pointerId)) {
            const samples = e.getCoalescedEvents?.();
            if (samples?.length) {
                for (const sample of samples) move(sample, rect);
                return;
            }
        }
        move(e, rect);
    });

    // A held finger or pen opens the context menu in the form itself.
    let lastPressKind = "mouse";
    canvas.addEventListener("pointerdown", e => {
        lastPressKind = e.pointerType;
        // Without capture the browser breaks off a drag at the canvas edge.
        canvas.setPointerCapture(e.pointerId);
        activePointers.add(e.pointerId);
        canvas.focus();
        button(e, true, canvas.getBoundingClientRect());
    });

    canvas.addEventListener("pointerup", e => {
        if (!activePointers.delete(e.pointerId)) return;
        // Implicit release after pointerup is sufficient. A later
        // lostpointercapture must not cancel an already committed stroke.
        button(e, false, canvas.getBoundingClientRect());
    });

    function cancelPointer(e) {
        if (activePointers.delete(e.pointerId)) zf().OnPointerCancel(e.pointerId);
    }
    canvas.addEventListener("pointercancel", cancelPointer);
    canvas.addEventListener("lostpointercapture", cancelPointer);
    window.addEventListener("blur", () => {
        for (const id of activePointers) {
            activePointers.delete(id);
            zf().OnPointerCancel(id);
        }
    });

    // the cursor leaving is a mouse concept; for touch pointerleave comes
    // right after every pointerup and must not reset hover
    canvas.addEventListener("pointerleave", e => {
        if (e.pointerType === "touch") return;
        zf().OnPointerLeave();
    });

    // The managed wheel API still takes whole units. Carry subpixel trackpad
    // motion across events instead of discarding it on every conversion.
    let remainderX = 0, remainderY = 0;
    window.addEventListener("blur", () => { remainderX = remainderY = 0; });
    canvas.addEventListener("wheel", e => {
        e.preventDefault();

        const scale = wheelScale(e);
        remainderX += e.deltaX * scale;
        remainderY += e.deltaY * scale;
        const x = Math.trunc(remainderX), y = Math.trunc(remainderY);
        if (!x && !y) return;
        remainderX -= x;
        remainderY -= y;
        const rect = canvas.getBoundingClientRect();
        zf().OnWheel(e.clientX - rect.left, e.clientY - rect.top, y, x);
    }, { passive: false });

    canvas.addEventListener("contextmenu", e => {
        e.preventDefault();

        // a hold of a finger or a pen: the form has opened the menu already
        const kind = e.pointerType || lastPressKind;
        if (kind === "touch" || kind === "pen") return;

        const rect = canvas.getBoundingClientRect();
        zf().OnContextMenu(e.clientX - rect.left, e.clientY - rect.top);
    });

    canvas.addEventListener("keydown", forwardKeyDown);

    canvas.addEventListener("keyup", e => zf().OnKeyUp(e.code, modifiers(e)));

    // focus passing to the hidden text area of a text field is not the page losing it
    canvas.addEventListener("blur", e => {
        if (imeInput && e.relatedTarget === imeInput) return;
        zf().OnFocusLost();
    });

    document.addEventListener("visibilitychange", () =>
        zf().OnVisibilityChange(document.visibilityState === "visible"));

    // "reduce motion" in the system settings — the browser gives it as a media
    // query, and a change of the setting on the fly as well
    reducedMotion.addEventListener("change", e => zf().OnReducedMotionChange(e.matches));

    // light or dark in the system settings; .NET re-reads the accent along with it
    darkScheme.addEventListener("change", () => zf().OnColorSchemeChange());

    // forced colors on or off — the browser's high contrast
    forcedColors.addEventListener("change", () => zf().OnColorSchemeChange());

    // the browser's text size changed: the probe's em changed with it, and .NET
    // re-reads the appearance along with the text scale
    let probeWidth = textProbe().getBoundingClientRect().width;
    new ResizeObserver(() => {
        const width = textProbe().getBoundingClientRect().width;
        if (width === probeWidth) return;

        probeWidth = width;
        zf().OnColorSchemeChange();
    }).observe(textProbe());

    // pagehide rather than beforeunload: on mobile the latter often doesn't come
    window.addEventListener("pagehide", () => zf().OnPageHide());

    // ResizeObserver rather than window.onresize: the canvas may change size
    // without the window changing — in a CSS grid, for example
    new ResizeObserver(() => { resize(); placeMirror(); }).observe(canvas);
    window.addEventListener("resize", () => resize());

    initHistory();
    resize();
}

// ==== the page's history ====
// A navigation stack's pages are entries of the page's history, the stack's route after
// the #. Every entry we push carries its index: a popstate then tells back from forward,
// and how far. The stack's own backs go through history.go too, and the popstate they
// cause is ours, not the user's — it is counted and kept from .NET.

function readInitialRoute() {
    const route = location.hash.slice(1);
    try {
        return decodeURIComponent(route);
    } catch (error) {
        // A pasted fragment with a literal percent must not prevent module startup.
        if (error instanceof URIError) return route;
        throw error;
    }
}

const initialHash = readInitialRoute();
let historyIndex = 0;
let ignoredPops = 0;

function initHistory() {
    // a reload keeps the entries of before: the count starts over at this one
    history.replaceState({ zf: 0 }, "");
    historyIndex = 0;

    window.addEventListener("popstate", e => {
        const index = e.state && typeof e.state.zf === "number" ? e.state.zf : 0;

        if (ignoredPops > 0) {
            ignoredPops--;
            historyIndex = index;
            return;
        }

        if (index < historyIndex) {
            // back — by several entries when chosen from the back button's list
            const steps = historyIndex - index;
            historyIndex = index;

            for (let i = 0; i < steps; i++) {
                zf().OnHistoryBack();
            }
        } else if (index > historyIndex) {
            // forward: a page gone back from was dropped, there is nothing to go forward to
            ignoredPops++;
            history.go(historyIndex - index);
        }
    });
}

export function initialRoute() {
    return initialHash;
}

export function historyPush(location) {
    historyIndex++;
    history.pushState({ zf: historyIndex }, "", "#" + location);
}

export function historyReplace(location) {
    history.replaceState({ zf: historyIndex }, "", "#" + location);
}

export function historyBack(count) {
    if (count <= 0) {
        return;
    }

    ignoredPops++;
    history.go(-count);
}

// ==== the safe area ====
// env(safe-area-inset-*) is CSS only: a hidden element padded by it gives the numbers.
// Nonzero on a phone with a notch, when the page says viewport-fit=cover

let safeProbe = null;
let lastSafeArea = "";

function readSafeArea() {
    if (!safeProbe) {
        safeProbe = document.createElement("div");
        Object.assign(safeProbe.style, {
            position: "fixed", left: "0", top: "0", width: "0", height: "0",
            visibility: "hidden", pointerEvents: "none",
            paddingLeft: "env(safe-area-inset-left, 0px)",
            paddingTop: "env(safe-area-inset-top, 0px)",
            paddingRight: "env(safe-area-inset-right, 0px)",
            paddingBottom: "env(safe-area-inset-bottom, 0px)",
        });
        document.body.appendChild(safeProbe);
    }

    const style = getComputedStyle(safeProbe);
    const insets = [style.paddingLeft, style.paddingTop, style.paddingRight, style.paddingBottom]
        .map(value => parseFloat(value) || 0);

    const key = insets.join(",");
    if (key === lastSafeArea) {
        return;
    }

    lastSafeArea = key;
    zf().OnSafeArea(insets[0], insets[1], insets[2], insets[3]);
}

// Tab takes focus off the page, F keys and Backspace also have browser
// behavior — all of it is ours
function forwardKeyDown(e) {
    if (e.key !== "F5" && e.key !== "F12") {
        e.preventDefault();
    }
    zf().OnKeyDown(e.code, e.key, modifiers(e), e.repeat);
}

// ===== text input: input methods and on-screen keyboards =====
//
// A canvas takes keys but not text the way the system composes it: an input method
// (Chinese, Japanese, Korean) has nowhere to put its composition, and a phone shows
// no keyboard for it at all. While a text field of a form has the focus, a hidden
// text area stands at its caret and holds the page's focus: ordinary keys go on as
// keydown, the input method's composition comes as composition events, and a phone's
// keyboard types through beforeinput. The area itself always stays empty.

let imeInput = null;
let composing = false;

function ensureImeInput() {
    if (imeInput) return imeInput;

    imeInput = document.createElement("textarea");
    imeInput.setAttribute("autocomplete", "off");
    imeInput.setAttribute("autocorrect", "off");
    imeInput.setAttribute("autocapitalize", "off");
    imeInput.setAttribute("spellcheck", "false");
    imeInput.setAttribute("aria-hidden", "true");
    imeInput.tabIndex = -1;

    // invisible but focusable and placed: the candidate list opens at it. 16px keeps
    // mobile Safari from zooming the page in on focus
    Object.assign(imeInput.style, {
        position: "fixed", left: "0px", top: "0px", width: "1px", height: "1px",
        padding: "0", margin: "0", border: "0", outline: "none", resize: "none",
        overflow: "hidden", opacity: "0", color: "transparent", background: "transparent",
        caretColor: "transparent", fontSize: "16px", whiteSpace: "pre",
    });

    document.body.appendChild(imeInput);

    imeInput.addEventListener("keydown", e => {
        // the input method is composing: the key is its own (229 is "Process")
        if (e.isComposing || e.keyCode === 229) return;
        forwardKeyDown(e);
    });

    imeInput.addEventListener("keyup", e => {
        if (e.isComposing || e.keyCode === 229) return;
        zf().OnKeyUp(e.code, modifiers(e));
    });

    imeInput.addEventListener("compositionstart", () => {
        composing = true;
        zf().OnCompositionStart?.();
    });

    imeInput.addEventListener("compositionupdate", e => {
        if (!composing) return;
        const text = e.data ?? "";
        zf().OnCompositionUpdate(text, text.length);
    });

    imeInput.addEventListener("compositionend", e => {
        if (!composing) return;
        composing = false;
        zf().OnCompositionCommit(e.data ?? "");
        imeInput.value = "";
    });

    // A native Paste command supplies text even without clipboard-read permission.
    // Cancel its default insertion so it cannot produce a second beforeinput.
    imeInput.addEventListener("paste", e => {
        if (composing || !e.clipboardData) return;
        const text = e.clipboardData.getData("text/plain");
        if (!text) return;
        e.preventDefault();
        zf().OnPaste(text);
    });

    // a phone's keyboard: no keydown worth reading, the text comes here
    imeInput.addEventListener("beforeinput", e => {
        if (e.isComposing || composing ||
            e.inputType === "insertCompositionText" || e.inputType === "insertFromComposition") {
            return;
        }

        e.preventDefault();

        switch (e.inputType) {
            case "insertFromPaste": {
                const text = e.dataTransfer?.getData("text/plain") || e.data;
                if (text) zf().OnPaste(text);
                break;
            }
            case "historyUndo":
                pressKey("KeyZ", 2);
                break;
            case "historyRedo":
                pressKey("KeyY", 2);
                break;
            case "deleteWordBackward":
                pressKey("Backspace", 2);
                break;
            case "deleteWordForward":
                pressKey("Delete", 2);
                break;
            case "insertText":
            case "insertReplacementText":
                if (e.data) zf().OnTextInput(e.data);
                break;
            case "insertLineBreak":
            case "insertParagraph":
                pressKey("Enter");
                break;
            case "deleteContentBackward":
                pressKey("Backspace");
                break;
            case "deleteContentForward":
                pressKey("Delete");
                break;
        }
    });

    imeInput.addEventListener("input", () => {
        if (!composing) imeInput.value = "";
    });

    imeInput.addEventListener("blur", e => {
        // Some browsers deliver compositionend after blur. A later field
        // must never receive the old field's pending text.
        if (composing) {
            composing = false;
            imeInput.value = "";
            zf().OnCompositionCommit("");
        }
        if (e.relatedTarget === canvas) return;
        zf().OnFocusLost();
    });

    return imeInput;
}

function pressKey(code, mods = 0) {
    zf().OnKeyDown(code, code, mods, false);
    zf().OnKeyUp(code, mods);
}

// The focused field's caret, in the canvas's logical units: the hidden area goes there
// and takes the focus — called while the press that focused the field is handled, so
// a phone shows its keyboard
export function setTextInputArea(x, y, width, height) {
    const input = ensureImeInput();
    const rect = canvas.getBoundingClientRect();

    input.style.left = `${rect.left + x}px`;
    input.style.top = `${rect.top + y}px`;
    input.style.height = `${Math.max(1, height)}px`;

    if (document.activeElement !== input) {
        input.focus({ preventScroll: true });
    }
}

// No field has the focus: the canvas takes the keys back
export function clearTextInputArea() {
    if (imeInput && document.activeElement === imeInput) {
        canvas.focus({ preventScroll: true });
    }
}

let canvasScale = 0;
let webGlLost = false;

function resize() {
    if (webGlLost) return;
    // a turned phone moves its notch: the insets change with the size, or alone
    readSafeArea();

    const dpr = window.devicePixelRatio || 1;
    const rect = canvas.getBoundingClientRect();

    const width = Math.max(1, Math.round(rect.width * dpr));
    const height = Math.max(1, Math.round(rect.height * dpr));

    if (canvas.width === width && canvas.height === height && canvasScale === dpr) {
        return;
    }

    canvas.width = width;
    canvas.height = height;
    canvasScale = dpr;
    // OnResize synchronously supplies a complete replacement frame.
    imageData = imageBytes = bandBytes = null;

    zf().OnResize(width, height, dpr);
}

export function present(pixels, width, height) {
    if (!imageData || imageData.width !== width || imageData.height !== height) {
        allocateFrame(width, height);
    }

    pixels.copyTo(imageBytes);
    ctx.putImageData(imageData, 0, 0);
}

export function presentBand(rows, x, y, width, height) {
    // A resize always presents the full frame first. Copy whole rows in one
    // interop call, but submit only the clipped rectangle to the canvas.
    const stride = imageData.width * 4;
    const start = y * stride;
    const length = height * stride;
    if (!bandBytes || bandBytes.byteOffset !== imageBytes.byteOffset + start || bandBytes.byteLength !== length) {
        bandBytes = imageBytes.subarray(start, start + length);
    }
    rows.copyTo(bandBytes);
    ctx.putImageData(imageData, 0, 0, x, y, width, height);
}

// A packed tile has no row padding. The raster surface in WASM remains the
// source of truth. Full frames and bands always overwrite the bytes they show.
export function presentTile(pixels, x, y, width, height) {
    if (!tileData || tileData.width !== width || tileData.height !== height) {
        tileData = ctx.createImageData(width, height);
        const data = tileData.data;
        tileBytes = new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
    }
    pixels.copyTo(tileBytes);
    ctx.putImageData(tileData, x, y);
}

function deliverFrame(timestamp) {
    frameRequested = false;
    zf().OnFrame(timestamp);
}

export function requestFrame() {
    if (frameRequested) return;
    frameRequested = true;
    requestAnimationFrame(deliverFrame);
}

function drainInvokes() {
    drainScheduled = false;
    zf().OnDrain();
}

export function scheduleDrain() {
    if (drainScheduled) return;
    drainScheduled = true;
    queueMicrotask(drainInvokes);
}

export function setCursor(cssCursor) {
    if (canvas) {
        canvas.style.cursor = cssCursor;
    }
}

export function setTitle(title) {
    if (title) {
        // while the title blinks for attention, the page's own title is the one kept
        // aside: the blinking goes on with the new one, and it comes back when it stops
        if (attentionTimer) {
            attentionTitle = title;
        } else {
            document.title = title;
        }
    }
}

// ===== attention and badge =====

let attentionTimer = 0;
let attentionTitle = "";

// Form.RequestAttention: the tab's title blinks with a mark while the page is in the
// background, and stops when the page is shown or focused. A page in front has the
// attention already, and nothing happens.
export function requestAttention() {
    if (attentionTimer || (!document.hidden && document.hasFocus())) {
        return;
    }

    attentionTitle = document.title;

    let marked = false;

    attentionTimer = setInterval(() => {
        marked = !marked;
        document.title = marked ? "\u25CF " + attentionTitle : attentionTitle;
    }, 1000);

    const stop = () => {
        // going to the background is a visibilitychange too: that one doesn't stop it
        if (document.hidden) {
            return;
        }

        clearInterval(attentionTimer);
        attentionTimer = 0;
        document.title = attentionTitle;

        window.removeEventListener("focus", stop);
        document.removeEventListener("visibilitychange", stop);
    };

    window.addEventListener("focus", stop);
    document.addEventListener("visibilitychange", stop);
}

// ===== notifications =====

// The Notification API: the page's own notifications, which the browser shows as the
// system's. The first one asks the user's permission; refused, it closes at once.
export function supportsNotifications() {
    return "Notification" in globalThis && Notification.permission !== "denied";
}

export function showNotification(id, title, body, icon) {
    if (!("Notification" in globalThis)) {
        zf().OnNotificationClosed(id);
        return;
    }

    const show = () => {
        const options = { body: body || undefined };

        if (icon) {
            options.icon = icon;
        }

        const notification = new Notification(title, options);

        notification.onclick = () => {
            // the page the notification is of comes forward, as a desktop application's
            // window would. The click is told before closing it: close() fires onclose at
            // once, and a notification closed first has no click to come
            window.focus();
            zf().OnNotificationClicked(id);
            notification.close();
        };

        notification.onclose = () => zf().OnNotificationClosed(id);
        notification.onerror = () => zf().OnNotificationClosed(id);
    };

    if (Notification.permission === "granted") {
        show();
        return;
    }

    Notification.requestPermission().then(permission => {
        if (permission === "granted") {
            show();
        } else {
            zf().OnNotificationClosed(id);
        }
    });
}

// The Badging API: the badge of an installed web application — on its icon in the
// taskbar or the dock. Chromium browsers have it; in a tab it does nothing.
export function supportsAppBadge() {
    return "setAppBadge" in navigator;
}

export function setAppBadge(count) {
    if (!("setAppBadge" in navigator)) {
        return;
    }

    const done = count > 0 ? navigator.setAppBadge(count) : navigator.clearAppBadge();

    // not installed, or not allowed: no badge, and no unhandled rejection either
    done?.catch?.(() => { });
}

export function viewportWidth() {
    return Math.round(window.innerWidth * (window.devicePixelRatio || 1));
}

export function viewportHeight() {
    return Math.round(window.innerHeight * (window.devicePixelRatio || 1));
}

export function devicePixelRatio() {
    return window.devicePixelRatio || 1;
}

export function baseUri() {
    return document.baseURI;
}

export async function readClipboard() {
    return await navigator.clipboard.readText();
}

export function setFavicon(dataUrl) {
    let link = document.querySelector("link[rel='icon']");

    if (!link) {
        link = document.createElement("link");
        link.rel = "icon";
        document.head.appendChild(link);
    }

    link.href = dataUrl;
}

// the page's theme-color as the page had it before the application touched it:
// undefined — not read yet, null — the page had none
let pageThemeColor;

/// The window's "title bar" in a browser: the page's color scheme — native scroll
/// bars, form controls, the canvas's surroundings — and its theme color, which a
/// phone's address bar and an installed app's title bar take. An empty background
/// gives the theme color back to what the page had.
export function setTitleBarAppearance(dark, background) {
    document.documentElement.style.colorScheme = dark ? "dark" : "light";

    let meta = document.querySelector("meta[name='theme-color']");

    if (pageThemeColor === undefined) {
        pageThemeColor = meta ? meta.content : null;
    }

    if (background) {
        if (!meta) {
            meta = document.createElement("meta");
            meta.name = "theme-color";
            document.head.appendChild(meta);
        }

        meta.content = background;
        return;
    }

    if (pageThemeColor === null) {
        meta?.remove();
    } else if (meta) {
        meta.content = pageThemeColor;
    }
}

export async function writeClipboard(text) {
    // a failure is ignored: writing without a user gesture is forbidden,
    // and crashing because permission was denied is wrong
    try {
        await navigator.clipboard?.writeText?.(text);
    } catch {
        // The in-app clipboard still works when the system clipboard is unavailable.
    }
}

export function pickFiles(accept, multiple) {
    return new Promise(resolve => {
        const input = document.createElement("input");
        input.type = "file";
        input.multiple = multiple;

        if (accept) {
            input.accept = accept;
        }

        // the browser doesn't report cancelling with an event everywhere: cancel is
        // not supported in all of them, so we rely on it and, without it, on an empty choice
        input.addEventListener("cancel", () => resolve(""));

        input.addEventListener("change", async () => {
            const files = Array.from(input.files ?? []);

            if (files.length === 0) {
                resolve("");
                return;
            }

            const payload = await Promise.all(files.map(async file => {
                const buffer = await file.arrayBuffer();
                const bytes = new Uint8Array(buffer);

                // base64 in parts: apply over the whole array overflows the stack
                let binary = "";
                for (let i = 0; i < bytes.length; i += 0x8000) {
                    binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
                }

                return { name: file.name, data: btoa(binary) };
            }));

            zf().OnFilesPicked(JSON.stringify(payload));
            resolve(payload.map(p => p.name).join("\n"));
        });

        input.click();
    });
}

export function downloadFile(fileName, base64) {
    const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
    const url = URL.createObjectURL(new Blob([bytes]));

    const link = document.createElement("a");
    link.href = url;
    link.download = fileName;
    link.click();

    // Firefox and Safari start the download asynchronously: revoking the address
    // right after click() used to take it away before the download began
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

// ==== files to save: the browser's save dialog, or a download ====
//
// Where the File System Access API is — Chromium on the desktop — showSaveFilePicker is
// the system's own save dialog, and its handle writes the very file the user chose. Its
// handles are kept here by an id, and the application names them by it. Elsewhere — Firefox,
// Safari, phones — the id is 0 and the file goes out as a download when it is written.

const savedFiles = new Map();
let nextSavedFile = 1;

// "id\nname"; an empty string — cancelled. The filters: JSON [{description, extensions}]
export async function pickSaveFile(suggestedName, filters) {
    if (typeof window.showSaveFilePicker !== "function") {
        return `0\n${suggestedName}`;
    }

    const types = JSON.parse(filters || "[]")
        .filter(f => f.extensions.length > 0)
        .map(f => ({ description: f.description, accept: { "application/octet-stream": f.extensions } }));

    try {
        const handle = await window.showSaveFilePicker({ suggestedName, types });
        const id = nextSavedFile++;
        savedFiles.set(id, handle);
        return `${id}\n${handle.name}`;
    } catch (error) {
        // the user closed the dialog
        if (error.name === "AbortError") {
            return "";
        }

        // refused — no user gesture behind the call, a sandboxed frame: a download then
        return `0\n${suggestedName}`;
    }
}

export async function writePickedFile(id, fileName, base64) {
    const handle = savedFiles.get(id);

    if (!handle) {
        downloadFile(fileName, base64);
        return;
    }

    const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
    const writable = await handle.createWritable();
    await writable.write(bytes);
    await writable.close();
}

// ==== native elements among the form's ====
//
// A NativeControlHost's slot: a div over the canvas, as large as the part of the host the
// form shows, cutting the element inside at the host's size. Positions come in the canvas's
// logical units — CSS pixels — and the canvas's own place on the page is added here.

const slots = new Map();
let nextSlot = 1;

export function createSlot() {
    const div = document.createElement("div");

    Object.assign(div.style, {
        position: "fixed",
        overflow: "hidden",
        display: "none",
        // above the canvas and the ARIA mirror: the element takes its own clicks
        zIndex: "1",
    });

    const id = nextSlot++;

    // the element took the keyboard by itself — a click into it: the form follows
    div.addEventListener("focusin", () => zf().OnSlotFocused(id));

    document.body.appendChild(div);
    slots.set(id, { div, element: null });

    return id;
}

// The element of the slot, made from a tag and its attributes, at the slot's corner
export function createSlotElement(id, tag, attributesJson) {
    const slot = slots.get(id);
    if (!slot) return null;

    const element = document.createElement(tag);
    const attributes = attributesJson ? JSON.parse(attributesJson) : {};

    for (const [name, value] of Object.entries(attributes)) {
        element.setAttribute(name, value);
    }

    Object.assign(element.style, { position: "absolute", left: "0px", top: "0px", border: "0", margin: "0" });

    slot.div.appendChild(element);
    slot.element = element;

    return element;
}

export function placeSlot(id, x, y, width, height, visibleX, visibleY, visibleWidth, visibleHeight) {
    const slot = slots.get(id);
    if (!slot) return;

    const rect = canvas.getBoundingClientRect();

    Object.assign(slot.div.style, {
        display: "block",
        left: `${rect.left + visibleX}px`,
        top: `${rect.top + visibleY}px`,
        width: `${visibleWidth}px`,
        height: `${visibleHeight}px`,
    });

    if (slot.element) {
        Object.assign(slot.element.style, {
            left: `${x - visibleX}px`,
            top: `${y - visibleY}px`,
            width: `${width}px`,
            height: `${height}px`,
        });
    }
}

export function hideSlot(id) {
    const slot = slots.get(id);
    if (slot) slot.div.style.display = "none";
}

export function focusSlot(id) {
    slots.get(id)?.element?.focus({ preventScroll: true });
}

export function destroySlotElement(id) {
    const slot = slots.get(id);
    if (!slot || !slot.element) return;

    slot.element.remove();
    slot.element = null;
}

export function destroySlot(id) {
    const slot = slots.get(id);
    if (!slot) return;

    slot.div.remove();
    slots.delete(id);
}