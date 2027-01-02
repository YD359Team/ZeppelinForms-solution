import { dotnet } from "./_framework/dotnet.js";
import * as zf from "./zf.js";

async function start() {
    const runtime = await dotnet.create();
    document.querySelector("#phase").textContent = "Loading fonts and controls…";

    // zf.js — копия из ZeppelinForms.Browser, лежит рядом в wwwroot.
    // Спред, а не сам объект модуля: пространство имён модуля —
    // экзотический объект, а рантайм ждёт обычный словарь функций
    runtime.setModuleImports("zf", { ...zf });

    // zf.js обращается к экспортам через globalThis.zfExports,
    // поэтому выставить их надо до запуска Main
    const exports = await runtime.getAssemblyExports("ZeppelinForms.Browser");
    globalThis.zfExports = exports.ZeppelinForms.Browser.Interop;

    const page = new URLSearchParams(location.search).get("page");
    const code = await runtime.runMain(runtime.getConfig().mainAssemblyName, page ? [page] : []);
    if (code) throw new Error("Showcase exited with code " + code);
    document.querySelector("#startup").remove();
}

try {
    await start();
} catch (error) {
    globalThis.startupFailed();
    throw error;
}