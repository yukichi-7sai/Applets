import { text } from "./history-text.js";

export class HistoryPreferences {
  constructor(call) {
    this.call = call;
    this.width = 260;
    this.autoRefresh = false;
    this.errorKey = "";
    this.loaded = false;
    this.reading = null;
    this.blocked = false;
    this.revision = null;
    this.refreshBeforeSave = false;
  }
  get error() {
    return this.errorKey ? text(this.errorKey) : "";
  }
  static valid(value) {
    return (
      Number.isInteger(value) &&
      value >= 180 &&
      value <= 360 &&
      (value - 180) % 20 === 0
    );
  }
  async read() {
    if (!this.loaded) {
      this.reading ??= (async () => {
        try {
          const snapshot = await this.call("uiState.get", {
            key: "gallery-view",
          });
          if (!snapshot || typeof snapshot.revision !== "string") throw Error();
          const value = snapshot.value;
          if (value != null) {
            if (
              typeof value !== "object" ||
              Array.isArray(value) ||
              Object.keys(value).some(
                (key) =>
                  !["schemaVersion", "cardWidth", "autoRefresh"].includes(key),
              ) ||
              value.schemaVersion !== 1 ||
              !HistoryPreferences.valid(value.cardWidth) ||
              (Object.hasOwn(value, "autoRefresh") &&
                typeof value.autoRefresh !== "boolean")
            )
              throw Error();
          }
          this.width = value?.cardWidth ?? 260;
          this.autoRefresh = value?.autoRefresh ?? false;
          this.revision = snapshot.revision;
        } catch {
          this.blocked = true;
          this.errorKey = "history.preferences.readFailed";
        }
        this.loaded = true;
      })();
      await this.reading;
    }
    return {
      cardWidth: this.width,
      autoRefresh: this.autoRefresh,
      error: this.error,
    };
  }
  async save(width, autoRefresh) {
    if (this.refreshBeforeSave) {
      this.loaded = false;
      this.reading = null;
      this.refreshBeforeSave = false;
    }
    await this.read();
    if (width === undefined) width = this.width;
    if (autoRefresh === undefined) autoRefresh = this.autoRefresh;
    if (!HistoryPreferences.valid(width))
      throw Error(text("history.preferences.invalidSize"));
    if (typeof autoRefresh !== "boolean")
      throw Error(text("history.preferences.invalidRefresh"));
    if (this.blocked) throw Error(this.error);
    try {
      const saved = await this.call("uiState.set", {
        key: "gallery-view",
        expectedRevision: this.revision,
        value: { schemaVersion: 1, cardWidth: width, autoRefresh },
      });
      this.revision = saved.revision;
      this.width = width;
      this.autoRefresh = autoRefresh;
      this.errorKey = "";
    } catch {
      this.refreshBeforeSave = true;
      this.errorKey = "history.preferences.saveFailed";
      throw Error(this.error);
    }
    return {
      cardWidth: this.width,
      autoRefresh: this.autoRefresh,
      error: this.error,
    };
  }
}
