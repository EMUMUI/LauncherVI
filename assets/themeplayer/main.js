import { createLoadingIndicator } from "./loading-indicator.js";

const params = new URLSearchParams(location.search);
const themeBase = params.get("themeBase");
const mode = params.get("mode");
const variant = params.get("variant");
const language = params.get("lang");
const canvas = document.getElementById("scene");
const bridge = window.chrome?.webview;
const post = (type, details = {}) => bridge?.postMessage({
  source: "launcher-theme-player", schemaVersion: 1, type, mode, ...details,
});
const errorMessage = (error) => error instanceof Error ? error.message : String(error);

// 显示器可以是 165Hz，主题场景不需要那么高的帧率：统一压到约 60fps。
// 每帧都要重画整块画布、并且让 DWM 合成一次，165fps→60fps 把这块开销降到三分之一左右；
// 60Hz 的机器上这里是等价空操作（本来就是 60）。
// 注意：这是全局替换 requestAnimationFrame，所以「跳过的那一帧」必须由自己重新排一次队，
// 否则渲染器那句 `rafId = requestAnimationFrame(onFrame)` 之后就没有下一帧了（画面直接停住）。
const themeFrameInterval = 1000 / 60;
const nativeRequestFrame = window.requestAnimationFrame.bind(window);
const nativeCancelFrame = window.cancelAnimationFrame.bind(window);
const frameWaiters = new Map();
let nextFrameId = 1;
let lastThemeFrame = 0;

function scheduleFrame(id) {
  const waiter = frameWaiters.get(id);
  if (!waiter) return;
  waiter.handle = nativeRequestFrame((timestamp) => {
    if (!frameWaiters.has(id)) return;
    if (timestamp - lastThemeFrame >= themeFrameInterval - 1) {
      lastThemeFrame = timestamp;
      frameWaiters.delete(id);
      waiter.callback(timestamp);
      return;
    }
    // 还没到下一格，再等一帧；不自己开定时器，免得和 vsync 抢节奏。
    scheduleFrame(id);
  });
}

window.requestAnimationFrame = (callback) => {
  const id = nextFrameId++;
  frameWaiters.set(id, { callback, handle: 0 });
  scheduleFrame(id);
  return id;
};

window.cancelAnimationFrame = (id) => {
  const waiter = frameWaiters.get(id);
  if (!waiter) return;
  frameWaiters.delete(id);
  if (waiter.handle) nativeCancelFrame(waiter.handle);
};

if (["en", "ja", "zh-CN", "zh-Hant"].includes(language)) document.documentElement.lang = language;
const indicator = mode === "game" ? createLoadingIndicator(variant, themeBase) : null;
let rendererStop;
let stopped = false;
let firstFrame = false;

function onFirstFrame() {
  if (firstFrame || stopped) return;
  firstFrame = true;
  indicator?.show();
  post("firstFrame");
}

function onVisibilityChanged() {
  indicator?.setSuspended(document.hidden);
  post("visibility", { hidden: document.hidden });
}

function onHostMessage(event) {
  if (event.data?.type === "loadingStatus") indicator?.setStatus(event.data);
}

function stop() {
  if (stopped) return;
  stopped = true;
  rendererStop?.();
  bridge?.removeEventListener("message", onHostMessage);
  document.removeEventListener("visibilitychange", onVisibilityChanged);
  indicator?.stop();
}

window.stopThemePlayback = stop;
window.addEventListener("pagehide", stop, { once: true });
window.addEventListener("error", (event) => {
  if (!stopped && event instanceof ErrorEvent) post("error", { message: event.message });
});
window.addEventListener("unhandledrejection", (event) => {
  if (!stopped) post("error", { message: errorMessage(event.reason) });
});
bridge?.addEventListener("message", onHostMessage);
document.addEventListener("visibilitychange", onVisibilityChanged);
onVisibilityChanged();

try {
  // A bad renderer must not take down the unrelated editions' module graphs.
  switch (variant) {
    case "iv": {
      const { startIvThemePlayback } = await import("./iv-renderer.js");
      if (!stopped) rendererStop = startIvThemePlayback(canvas, themeBase, mode, onFirstFrame);
      break;
    }
    case "v":
    case "v-legacy": {
      const { startVThemePlayback } = await import("./v-renderer.js");
      if (!stopped) rendererStop = startVThemePlayback(canvas, themeBase, mode, onFirstFrame, indicator);
      break;
    }
    case "v-new":
    case "ol": {
      const { startEditionThemePlayback } = await import("./edition-renderers.js");
      if (!stopped) rendererStop = startEditionThemePlayback(canvas, themeBase, mode, variant, onFirstFrame, indicator);
      break;
    }
    case "vi": {
      const { startViThemePlayback } = await import("./vi-renderer.js");
      if (!stopped) rendererStop = startViThemePlayback(canvas, themeBase, mode, onFirstFrame);
      break;
    }
    default:
      throw new Error(`Unsupported theme variant: ${variant}`);
  }
} catch (error) {
  if (!stopped) post("error", { message: errorMessage(error) });
  stop();
}
