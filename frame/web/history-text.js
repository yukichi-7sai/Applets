let messages = {};

export function setHistoryMessages(snapshot) {
  messages = snapshot.messages;
}

export function text(key, values = {}) {
  const template = Object.hasOwn(messages, key) ? messages[key] : key;
  return template.replace(/{{([^{}]+)}}/g, (token, name) =>
    Object.hasOwn(values, name) &&
    ["string", "number"].includes(typeof values[name])
      ? String(values[name])
      : token,
  );
}
