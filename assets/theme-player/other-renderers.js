import { startIvThemePlayback } from "./iv-renderer.js";
import { startVThemePlayback } from "./v-renderer.js";
import { startEditionThemePlayback } from "./edition-renderers.js";

export function startOtherThemePlayback(canvas, themeBase, mode, variant) {
  switch (variant) {
    case "iv":
      return startIvThemePlayback(canvas, themeBase, mode);
    case "v":
      return startVThemePlayback(canvas, themeBase, mode, false);
    case "v-legacy":
      return startVThemePlayback(canvas, themeBase, mode, true);
    case "v-new":
    case "ol":
      return startEditionThemePlayback(canvas, themeBase, mode, variant);
    default:
      postHostError(mode, `Unsupported scene renderer: ${variant}`);
      return () => {};
  }
}

function postHostError(mode, message) {
  const bridge = window.chrome && window.chrome.webview;
  if (bridge && typeof bridge.postMessage === "function") {
    bridge.postMessage({ source: "launcher-theme-player", schemaVersion: 1, type: "error", mode, message });
  }
}
