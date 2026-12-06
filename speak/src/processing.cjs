const { randomUUID } = require("node:crypto");
const { compileDictionary } = require("./dictionary-engine.cjs");
class InputError extends Error {
  constructor(key, values) {
    super(key);
    this.key = key;
    this.values = values;
    this.code = "INVALID_ARGUMENT";
  }
}
function validateDictionary(rows) {
  if (!Array.isArray(rows))
    throw new InputError("error.dictionaryList");
  const sources = new Set(),
    ids = new Set();
  return rows.map((row, index) => {
    if (
      !row ||
      typeof row.source !== "string" ||
      !row.source.trim() ||
      typeof row.replacement !== "string" ||
      !row.replacement.trim()
    )
      throw new InputError(
        "error.wordValues", { row: index + 1 },
      );
    if (sources.has(row.source))
      throw new InputError("error.duplicateSource", { row: index + 1 });
    if (typeof row.id !== "string" || !row.id || ids.has(row.id))
      throw new InputError("error.invalidRowId", { row: index + 1 });
    sources.add(row.source);
    ids.add(row.id);
    return { id: row.id, source: row.source, replacement: row.replacement };
  });
}
function parseCsv(text) {
  if (typeof text !== "string")
    throw new InputError("error.csvText");
  text = text.replace(/^\uFEFF/, "");
  const rows = [],
    sources = new Set();
  let fields = [],
    value = "",
    quoted = false,
    closed = false,
    started = false,
    record = 1;
  const invalid = (key) => {
    throw new InputError(key, { record });
  };
  const field = () => {
    fields.push(value);
    value = "";
    closed = false;
  };
  const finish = () => {
    field();
    if (started) {
      if (fields.length !== 2) invalid("error.csvColumns");
      if (fields.some((v) => !v.trim()))
        invalid("error.csvBlank");
      // Keep the first occurrence, matching the merge order across dictionaries.
      if (!sources.has(fields[0])) {
        sources.add(fields[0]);
        rows.push({
          id: randomUUID(),
          source: fields[0],
          replacement: fields[1],
        });
      }
    }
    fields = [];
    started = false;
    record++;
  };
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) {
      if (c === '"') {
        if (text[i + 1] === '"') {
          value += '"';
          i++;
        } else {
          quoted = false;
          closed = true;
        }
      } else value += c;
      continue;
    }
    if (c === "\r" || c === "\n") {
      if (c === "\r" && text[i + 1] === "\n") i++;
      finish();
      continue;
    }
    started = true;
    if (c === ",") {
      field();
      continue;
    }
    if (closed) invalid("error.csvAfterQuote");
    if (c === '"') {
      if (value) invalid("error.csvQuotePosition");
      quoted = true;
    } else value += c;
  }
  if (quoted) invalid("error.csvUnclosed");
  if (started || fields.length || value) finish();
  return validateDictionary(rows);
}
function exportCsv(rows) {
  const quote = (value) =>
    /[",\r\n]/.test(value) ? '"' + value.replaceAll('"', '""') + '"' : value;
  return validateDictionary(rows)
    .map((row) => `${quote(row.source)},${quote(row.replacement)}`)
    .join("\r\n");
}
function dictionaryIndex(rows) {
  return compileDictionary(validateDictionary(rows));
}
function replaceText(text, index, ignoreCase = false) {
  return index.replace(text, ignoreCase);
}
const graphemes = new Intl.Segmenter("ja", { granularity: "grapheme" });
const sentences = new Intl.Segmenter("ja", { granularity: "sentence" });
function splitText(text, target, protectedRanges = [], options = {}) {
  if (!Number.isSafeInteger(target) || target < 1)
    throw new InputError("error.targetLength");
  if (!text.trim()) throw new InputError("error.emptyText");
  const {
    splitMode = "sentences",
    splitCharacters = ".!?。！？．｡",
    splitOnNewline = true,
    splitOnSpace = false,
  } = options;
  if (
    !["characters", "sentences"].includes(splitMode) ||
    typeof splitCharacters !== "string" ||
    typeof splitOnNewline !== "boolean" ||
    typeof splitOnSpace !== "boolean"
  )
    throw new InputError("error.splitCharacters");
  const delimiters = new Set(
    Array.from(graphemes.segment(splitCharacters), ({ segment }) => segment),
  );
  const atomic = [...protectedRanges];
  for (const match of text.matchAll(
    /(?:https?:\/\/|www\.)\S+|[0-9０-９]+(?:[.,．，][0-9０-９]+)+|[A-Za-z0-9_]+(?:['’-][A-Za-z0-9_]+)*/g,
  ))
    atomic.push({ start: match.index, end: match.index + match[0].length });
  atomic.sort((a, b) => a.start - b.start || b.end - a.end);
  const units = Array.from(graphemes.segment(text));
  const sentenceEnds =
    splitMode === "sentences"
      ? new Set(
          Array.from(
            sentences.segment(text),
            ({ index, segment }) => index + segment.length,
          ),
        )
      : undefined;
  const candidates = [];
  let rangeIndex = 0,
    protectedUntil = 0,
    pendingBoundary = false,
    lastContentN = 0;
  const closing = /[」』）)\]】〉》”’]/u;
  const isDelimiter = (unit) =>
    delimiters.has(unit) ||
    (splitOnNewline && /[\r\n\u2028\u2029]/u.test(unit)) ||
    (splitOnSpace && /^[\t\p{Zs}]+$/u.test(unit));
  for (let n = 1; n <= units.length; n++) {
    const position = n === units.length ? text.length : units[n].index;
    const previous = units[n - 1].segment;
    if (previous.trim()) lastContentN = n;
    pendingBoundary = sentenceEnds
      ? sentenceEnds.has(position)
      : isDelimiter(previous) || (pendingBoundary && closing.test(previous));
    while (rangeIndex < atomic.length && atomic[rangeIndex].start < position)
      protectedUntil = Math.max(protectedUntil, atomic[rangeIndex++].end);
    if (
      !pendingBoundary ||
      position < protectedUntil ||
      (!sentenceEnds &&
        n < units.length &&
        (closing.test(units[n].segment) || delimiters.has(units[n].segment)))
    )
      continue;
    candidates.push({ n, position, lastContentN });
  }
  const chunks = [];
  let start = 0,
    startN = 0,
    cursor = 0;
  while (start < text.length) {
    if (units.length - startN <= target) {
      const rest = text.slice(start);
      if (rest.trim()) chunks.push(rest);
      else if (chunks.length) chunks[chunks.length - 1] += rest;
      break;
    }
    const desired = startN + target;
    while (
      cursor < candidates.length &&
      (candidates[cursor].n <= startN ||
        candidates[cursor].lastContentN <= startN)
    )
      cursor++;
    if (cursor === candidates.length) {
      const rest = text.slice(start);
      if (rest.trim()) chunks.push(rest);
      else if (chunks.length) chunks[chunks.length - 1] += rest;
      break;
    }
    while (
      cursor + 1 < candidates.length &&
      candidates[cursor + 1].n <= desired
    )
      cursor++;
    let best = candidates[cursor];
    const next = candidates[cursor + 1];
    if (next && Math.abs(next.n - desired) < Math.abs(best.n - desired))
      best = next;
    const part = text.slice(start, best.position);
    if (part.trim()) chunks.push(part);
    else if (chunks.length) chunks[chunks.length - 1] += part;
    else {
      startN = best.n;
      continue;
    }
    start = best.position;
    startN = best.n;
  }
  return chunks;
}
function settings(value = {}) {
  const result = {
    additionTiming: "before-split",
    prefixText: "",
    prefixNewline: true,
    suffixText: "",
    suffixNewline: true,
    splitEnabled: true,
    splitMode: "sentences",
    targetCharacters: 300,
    splitCharacters: ".!?。！？．｡",
    splitOnNewline: true,
    splitOnSpace: false,
    dictionaryEnabled: true,
    dictionaryIgnoreCase: true,
    startMode: "first",
    startCount: 2,
    startSeconds: 0,
    ...value,
  };
  if (
    !["before-split", "after-split"].includes(result.additionTiming) ||
    typeof result.prefixText !== "string" ||
    typeof result.prefixNewline !== "boolean" ||
    typeof result.suffixText !== "string" ||
    typeof result.suffixNewline !== "boolean" ||
    !Number.isSafeInteger(result.targetCharacters) ||
    result.targetCharacters < 1 ||
    !Number.isSafeInteger(result.startCount) ||
    result.startCount < 1 ||
    typeof result.startSeconds !== "number" ||
    !Number.isFinite(result.startSeconds) ||
    result.startSeconds < 0 ||
    typeof result.splitEnabled !== "boolean" ||
    !["characters", "sentences"].includes(result.splitMode) ||
    typeof result.splitCharacters !== "string" ||
    typeof result.splitOnNewline !== "boolean" ||
    typeof result.splitOnSpace !== "boolean" ||
    typeof result.dictionaryEnabled !== "boolean" ||
    typeof result.dictionaryIgnoreCase !== "boolean" ||
    !["first", "count", "all", "delay"].includes(result.startMode)
  )
    throw new InputError("error.speechSettings");
  return result;
}
function createProcessor() {
  let cachedRevision, config;
  const emptyIndex = dictionaryIndex([]);
  return (text, value, revision, preparedIndex) => {
    if (typeof text !== "string" || !text.trim())
      throw new InputError("error.emptyText");
    if (cachedRevision !== revision || !config) {
      config = settings(value);
      cachedRevision = revision;
    }
    const addText = (
      part,
      prefix = config.prefixText,
      suffix = config.suffixText,
    ) =>
      (config.prefixText.trim()
        ? prefix + (config.prefixNewline ? "\n" : "")
        : "") +
      part +
      (config.suffixText.trim()
        ? (config.suffixNewline ? "\n" : "") + suffix
        : "");
    const convert = (value) =>
      config.dictionaryEnabled
        ? replaceText(
            value,
            preparedIndex ?? emptyIndex,
            config.dictionaryIgnoreCase,
          )
        : { text: value, ranges: [] };
    const afterSplit = config.additionTiming === "after-split";
    const replaced = convert(afterSplit ? text : addText(text));
    let segments = config.splitEnabled
      ? splitText(
          replaced.text,
          config.targetCharacters,
          replaced.ranges,
          config,
        )
      : [replaced.text];
    if (afterSplit) {
      const prefix = convert(config.prefixText).text;
      const suffix = convert(config.suffixText).text;
      segments = segments.map((part) => addText(part, prefix, suffix));
    }
    const startPolicy = {
      mode: config.startMode,
      ...(config.startMode === "count"
        ? { count: config.startCount }
        : config.startMode === "delay"
          ? { seconds: config.startSeconds }
          : {}),
    };
    return {
      text: afterSplit ? segments.join("") : replaced.text,
      segments,
      startPolicy,
    };
  };
}
module.exports = {
  InputError,
  validateDictionary,
  parseCsv,
  exportCsv,
  dictionaryIndex,
  replaceText,
  splitText,
  settings,
  createProcessor,
};
