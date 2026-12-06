import { text } from "./history-text.js";

/** Encoded thumbnails live only in this mounted page; stale reads cannot refill a released cache. */
export class MemoryImages {
  constructor(call, visible, changed) {
    this.call = call;
    this.visible = visible;
    this.changed = changed;
    this.entries = new Map();
    this.sources = new Map();
    this.epoch = 0;
  }
  async source(item) {
    const existing = this.sources.get(item.path);
    if (existing) return existing;
    const epoch = this.epoch;
    const promise = (async () => {
      const source = await this.call("sourceImages.register", {
        key: item.storageKey,
        pointer: item.pointer,
        file: item.path,
      });
      if (
        epoch !== this.epoch ||
        !this.visible() ||
        this.sources.get(item.path) !== promise
      ) {
        void this.call("sourceImages.release", { ids: [source.id] }).catch(
          () => {},
        );
        throw new DOMException("Page closed", "AbortError");
      }
      return source;
    })();
    this.sources.set(item.path, promise);
    try {
      return await promise;
    } catch (error) {
      if (this.sources.get(item.path) === promise)
        this.sources.delete(item.path);
      throw error;
    }
  }
  async image(item, width, height, signal) {
    signal?.throwIfAborted();
    const key = JSON.stringify([item.path, width, height]);
    let entry = this.entries.get(key);
    if (!entry) {
      entry = {
        file: item.path,
        controller: new AbortController(),
        consumers: 0,
        url: null,
      };
      this.entries.set(key, entry);
      entry.promise = this.load(entry, item, width, height);
    }

    entry.consumers++;
    const lifetime = entry.controller.signal;
    const request = signal ? AbortSignal.any([signal, lifetime]) : lifetime;
    let abort;
    try {
      const cancelled = new Promise((_, reject) => {
        abort = () => reject(request.reason);
        request.addEventListener("abort", abort, { once: true });
      });
      const url = await Promise.race([entry.promise, cancelled]);
      request.throwIfAborted();
      Object.assign(item, entry.info);
      this.changed(item);
      return url;
    } catch (error) {
      if (!request.aborted && this.visible() && error.name !== "AbortError") {
        item.status = "error";
        item.error = "history.image.loadFailed";
        this.changed(item);
      }
      throw error;
    } finally {
      request.removeEventListener("abort", abort);
      entry.consumers--;
      if (!entry.consumers && !entry.url && this.entries.get(key) === entry)
        this.release(key, entry);
    }
  }

  async load(entry, item, width, height) {
    const signal = entry.controller.signal;
    let bitmap, canvas;
    try {
      const source = await this.source(item);
      signal.throwIfAborted();
      const response = await fetch(source.url, { signal, cache: "no-store" });
      if (!response.ok) throw Error(text("history.image.loadFailed"));
      const blob = await response.blob();
      signal.throwIfAborted();
      bitmap = await createImageBitmap(blob);
      signal.throwIfAborted();
      const scale = Math.min(1, width / bitmap.width, height / bitmap.height);
      canvas = document.createElement("canvas");
      canvas.width = Math.max(1, Math.floor(bitmap.width * scale));
      canvas.height = Math.max(1, Math.floor(bitmap.height * scale));
      canvas
        .getContext("2d")
        .drawImage(bitmap, 0, 0, canvas.width, canvas.height);
      entry.info = {
        resolution: `${bitmap.width}×${bitmap.height}`,
        sizeText: `${(blob.size / 1024 / 1024).toFixed(2)} MB`,
      };
      bitmap.close();
      bitmap = null;
      const thumbnail = await new Promise((resolve, reject) =>
        canvas.toBlob(
          (value) =>
            value
              ? resolve(value)
              : reject(Error(text("history.image.loadFailed"))),
          "image/png",
        ),
      );
      signal.throwIfAborted();
      entry.url = URL.createObjectURL(thumbnail);
      return entry.url;
    } finally {
      bitmap?.close();
      if (canvas) {
        canvas.width = 1;
        canvas.height = 1;
      }
    }
  }
  retain(files) {
    for (const [key, entry] of this.entries)
      if (!files.has(entry.file)) this.release(key, entry);
    for (const [file, pending] of this.sources)
      if (!files.has(file)) {
        this.sources.delete(file);
        void pending
          .then((source) =>
            this.call("sourceImages.release", { ids: [source.id] }),
          )
          .catch(() => {});
      }
  }
  release(key, entry) {
    this.entries.delete(key);
    entry.controller.abort(new DOMException("Page closed", "AbortError"));
    if (entry.url) URL.revokeObjectURL(entry.url);
  }
  clear() {
    this.epoch++;
    for (const [key, entry] of this.entries) this.release(key, entry);
    for (const pending of this.sources.values())
      void pending
        .then((source) =>
          this.call("sourceImages.release", { ids: [source.id] }),
        )
        .catch(() => {});
    this.sources.clear();
  }
}
