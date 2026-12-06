const fs = require("node:fs/promises");
const path = require("node:path");
const { randomUUID } = require("node:crypto");
const {
  InputError,
  parseCsv,
  exportCsv,
  createProcessor,
  dictionaryIndex,
} = require("./src/processing.cjs");
const { DictionaryStore } = require("./src/dictionary-store.cjs");
const manifest = require("./extension.json");
const emptyIndex = dictionaryIndex([]);
const field = (key, title, readOnly = false) => ({
  key,
  title,
  type: "string",
  presentation: "multiline",
  readOnly,
});
const dialog = (title, fields, values, submit, revision) => ({
  dialog: { title, fields, values, submit, revision },
});
function createExtension() {
  let context, dictionaries;
  const t = (key, values) => context.localization.t(key, values);
  const errorMessage = (error) => error instanceof InputError ? t(error.key, error.values) : error.message;
  const withLocalizedErrors = (handler) => async (...args) => {
    try {
      return await handler(...args);
    } catch (error) {
      if (error instanceof InputError) error.message = errorMessage(error);
      throw error;
    }
  };
  const processText = createProcessor();
  const current = () =>
    Object.fromEntries(
      manifest.settings.map((setting) => [
        setting.key,
        context.settings.get(setting.key, setting.default),
      ]),
    );
  const localPlan = (text) => {
    const config = current();
    const index = config.dictionaryEnabled
      ? dictionaries.snapshot?.index
      : emptyIndex;
    if (!index)
      throw new InputError(
        "error.reloadSettings",
      );
    return processText(text, config, JSON.stringify(config), index);
  };
  const auditionDialog = (connections, values, revision) =>
    dialog(
      t("audition.title"),
      [
        {
          ...field("text", t("speech.text")),
          initialFocus: true,
          required: true,
          description:
            t("audition.description"),
        },
        {
          key: "connectionId",
          title: t("audition.connection"),
          type: "select",
          options: [
            { value: "", label: t("audition.defaultConnection") },
            ...connections.map(({ id, name }) => ({ value: id, label: name })),
          ],
          description: connections.length
            ? t("audition.connectionHint")
            : t("audition.noConnections"),
        },
      ],
      {
        text: values.text ?? t("audition.sample"),
        connectionId: values.connectionId ?? "",
      },
      {
        id: "audition.speak",
        title: t("audition.play"),
        disabled: !connections.length,
      },
      revision,
    );
  const sourceRow = (state, id) => {
    const row = state.entries.find((entry) => entry.id === id);
    if (!row)
      throw new InputError("error.missingDictionary");
    return row;
  };
  const importPreview = (csv, target, state, name = "", id) => {
    const rows = parseCsv(csv);
    return dialog(
      t("dictionary.importCount", { count: rows.length }),
      [
        ...(target === "source"
          ? [
              {
                key: "name",
                title: t("dictionary.name"),
                type: "string",
                required: true,
                initialFocus: true,
              },
            ]
          : []),
        field("preview", t("dictionary.contents"), true),
      ],
      {
        csv,
        target,
        name,
        id,
        preview:
          rows
            .slice(0, 20)
            .map((row) => `${row.source} → ${row.replacement}`)
            .join("\n") + (rows.length > 20 ? "\n" + t("dictionary.previewTotal", { count: rows.length }) : ""),
      },
      {
        id: "csv.apply",
        title:
          target === "user" ? t("dictionary.replaceUser") : t("dictionary.import"),
        primary: true,
      },
      state.revision,
    );
  };
  const userDialog = (state, row) =>
    dialog(
      row ? t("word.edit") : t("word.add"),
      [
        { ...field("source", t("word.source")), required: true, initialFocus: true },
        { ...field("replacement", t("word.replacement")), required: true },
      ],
      {
        id: row?.id,
        source: row?.source ?? "",
        replacement: row?.replacement ?? "",
      },
      { id: "user.save", title: t("dialog.ok"), primary: true },
      state.revision,
    );
  const userPanels = (state) => [
    {
      id: "user-words",
      title: t("settingsTabs.user-dictionary.title"),
      columns: [
        { key: "source", title: t("word.source") },
        { key: "replacement", title: t("word.replacement") },
      ],
      list: { titleKey: "source" },
      actions: [{ id: "user.add", title: t("word.add"), role: "add" }],
      rows: state.userRows.map((row) => ({
        id: row.id,
        values: { ...row },
        actions: [
          {
            id: "user.edit",
            title: t("word.edit"),
            role: "edit",
            rowId: row.id,
          },
          {
            id: "user.delete",
            title: t("word.delete"),
            role: "delete",
            rowId: row.id,
            confirm: t("word.confirmDelete", { word: row.source }),
          },
        ],
      })),
    },
  ];
  const sourcePanels = (state) => [
    {
      id: "source-dictionaries",
      title: t("settingsTabs.source-dictionaries.title"),
      columns: [
        { key: "name", title: t("dictionary.name") },
        { key: "count", title: t("dictionary.count") },
        { key: "priority", title: t("dictionary.priority") },
      ],
      list: { titleKey: "name", enabledKey: "enabled" },
      actions: [
        {
          id: "source.import",
          title: t("dictionary.importCsv"),
          icon: "download",
          role: "add",
        },
        { id: "source.order", title: t("dictionary.reorder"), role: "order" },
      ],
      rows: state.entries.map((row, i) => ({
        id: row.id,
        values: {
          id: row.id,
          name: row.name,
          count: String(row.count),
          priority: String(i + 1),
          enabled: row.enabled,
        },
        actions: [
          {
            id: "source.edit",
            title: t("dictionary.rename"),
            role: "edit",
            rowId: row.id,
          },
          {
            id: "source.toggle",
            title: t("dictionary.toggle"),
            role: "toggle",
            rowId: row.id,
          },
          {
            id: "source.delete",
            title: t("dictionary.delete"),
            role: "delete",
            rowId: row.id,
            confirm: t("dictionary.confirmDelete", { name: row.name, count: row.count }),
          },
          {
            id: "source.replace",
            title: t("dictionary.reimport"),
            icon: "download",
            rowId: row.id,
          },
        ],
      })),
    },
  ];
  const reload = async () => {
    await dictionaries.reload();
    await context.providers.changed();
  };
  return {
    async activate(value) {
      context = value;
      dictionaries = new DictionaryStore(context.storage.files, t);
      context.storage.files.onScopeChanged(reload);
      context.localization.onChanged(() => context.providers.changed());
      await dictionaries.reload();
    },
    onMcpTool: withLocalizedErrors(async (request, signal) => {
      if (
        request.moduleId !== "at365.speak.read-aloud" ||
        request.name !== "appdock_speech_speak"
      )
        throw new InputError("error.missingTool");
      await dictionaries.ready();
      const config = request.settings.value;
      const index =
        config.dictionaryEnabled === false
          ? emptyIndex
          : dictionaries.current(request.settings.storageScope).index;
      const plan = processText(
        request.input.text,
        config,
        request.settings.revision,
        index,
      );
      signal.throwIfAborted();
      const { connectionId, connectionName, instructions } = request.input;
      const connectionNameMatch = config.connectionNameMatch === "exact" ? "exact" : "prefix";
      await context.appdock.call("tts.sequences.speak", {
        segments: plan.segments,
        startPolicy: plan.startPolicy,
        ...(connectionId !== undefined ? { connectionId } : {}),
        ...(connectionName !== undefined
          ? { connectionName, connectionNameMatch }
          : {}),
        ...(instructions !== undefined ? { instructions } : {}),
      });
      return { accepted: true };
    }),
    onProviderRequest: withLocalizedErrors(async (request, signal) => {
      if (
        request.actor.external ||
        request.actor.kind !== "host" ||
        request.params.providerId !== "helpers"
      )
        throw new InputError("error.settingsOnly");
      await dictionaries.ready();
      const values = request.params.values ?? {},
        state = dictionaries.snapshot,
        rev = state?.revision ?? "unavailable";
      const authorize = async () => {
        signal.throwIfAborted();
        await context.providers.authorize(request.authorization);
      };
      const expected = request.params.expectedRevision;
      const assertRevision = () => {
        if (expected !== rev)
          throw Object.assign(
            new Error(t("error.changed")),
            { code: "CONFLICT" },
          );
      };
      try {
        switch (request.method) {
          case "snapshot": {
            const reloadAction = {
              id: "dictionary.reload",
              icon: "refresh",
              title: t("dictionary.reload"),
            };
            const warning = dictionaries.error && {
              title: t("dictionary.loadFailed"),
              warning: t("dictionary.loadWarning", { reason: errorMessage(dictionaries.error) }),
              action: reloadAction,
            };
            return {
              revision: rev,
              available: true,
              tabs: [
                {
                  id: "settings",
                  panels: [],
                  toolbar: [
                    ...(warning ? [warning] : []),
                    { id: "text.open", title: t("preview.title") },
                    { id: "audition.open", title: t("audition.action") },
                  ],
                },
                {
                  id: "user-dictionary",
                  panels: state
                    ? userPanels(state)
                    : [{ id: "user-words", title: t("settingsTabs.user-dictionary.title") }],
                  toolbar: state
                    ? [
                        {
                          title: t("dictionary.importMenu"),
                          icon: "download",
                          items: [
                            { id: "csv.open", title: t("dictionary.importFile") },
                            {
                              id: "csv.paste",
                              title: t("dictionary.paste"),
                            },
                          ],
                        },
                        { id: "csv.export", title: t("dictionary.export"), icon: "upload" },
                        warning || reloadAction,
                      ]
                    : [warning || reloadAction],
                },
                {
                  id: "source-dictionaries",
                  panels: state
                    ? sourcePanels(state)
                    : [{ id: "source-dictionaries", title: t("settingsTabs.source-dictionaries.title") }],
                  toolbar: [warning || reloadAction],
                },
              ],
            };
          }
          case "prepare":
            if (Object.keys(request.params.value ?? {}).length)
              throw new InputError("error.csvStorage");
            return { plan: { value: {} } };
          case "dictionary.reload":
            await authorize();
            await reload();
            return {};
        }
        if (!state)
          throw new InputError(
            "error.checkFiles",
          );
        const rowId = request.params.rowId ?? values.id;
        switch (request.method) {
          case "user.add":
            return userDialog(state);
          case "user.edit": {
            const row = state.userRows.find((row) => row.id === rowId);
            if (!row) throw new InputError("error.missingWord");
            return userDialog(state, row);
          }
          case "user.save": {
            assertRevision();
            const rows = state.userRows.map((row) => ({ ...row })),
              index = values.id
                ? rows.findIndex((row) => row.id === values.id)
                : -1;
            if (values.id && index < 0)
              throw new InputError("error.missingWord");
            const row = {
              id: values.id ?? randomUUID(),
              source: values.source,
              replacement: values.replacement,
            };
            if (index < 0) rows.push(row);
            else rows[index] = row;
            await dictionaries.replaceUser(
              exportCsv(rows),
              expected,
              authorize,
            );
            return {};
          }
          case "user.delete":
            assertRevision();
            if (!state.userRows.some((row) => row.id === rowId))
              throw new InputError("error.missingWord");
            await dictionaries.replaceUser(
              exportCsv(state.userRows.filter((row) => row.id !== rowId)),
              expected,
              authorize,
            );
            return {};
          case "csv.paste":
            return dialog(
              t("dictionary.paste"),
              [{ ...field("csv", t("dictionary.userCsv")), initialFocus: true }],
              { csv: "" },
              { id: "csv.preview", title: t("dictionary.previewImport") },
              rev,
            );
          case "csv.open":
          case "source.import":
          case "source.replace": {
            const source =
              request.method === "source.replace"
                ? sourceRow(state, rowId)
                : undefined;
            const file = await context.ui.pickFile("csv");
            if (!file) return {};
            const csv = new TextDecoder("utf-8", {
              fatal: true,
              ignoreBOM: true,
            }).decode(await fs.readFile(file));
            await authorize();
            return importPreview(
              csv,
              request.method === "csv.open" ? "user" : "source",
              state,
              source?.name ?? path.basename(file, path.extname(file)),
              source?.id,
            );
          }
          case "csv.preview":
            return importPreview(values.csv, "user", state);
          case "csv.apply": {
            assertRevision();
            if (values.target === "user") {
              await dictionaries.replaceUser(values.csv, expected, authorize);
              return {
                feedback: t("dictionary.savedCount", { count: parseCsv(values.csv).length }),
              };
            }
            if (values.target !== "source")
              throw new InputError("error.invalidTarget");
            const warning = await dictionaries.importSource(
              values.csv,
              values.name,
              values.id,
              expected,
              authorize,
            );
            return {
              feedback: t("dictionary.imported"),
              value: { saved: true },
              ...(warning ? { warning } : {}),
            };
          }
          case "csv.export": {
            const file = await context.ui.pickSaveFile("csv");
            if (!file) return {};
            await authorize();
            await fs.writeFile(file, state.userFile.text ?? "", "utf8");
            return { feedback: t("dictionary.exported") };
          }
          case "source.edit": {
            const row = sourceRow(state, rowId);
            return dialog(
              t("dictionary.rename"),
              [
                {
                  key: "name",
                  title: t("dictionary.name"),
                  type: "string",
                  required: true,
                  initialFocus: true,
                },
              ],
              { id: row.id, name: row.name },
              { id: "source.save", title: t("dialog.ok"), primary: true },
              rev,
            );
          }
          case "source.save":
          case "source.toggle":
          case "source.delete":
          case "source.order": {
            assertRevision();
            const method = request.method;
            const warning = await dictionaries.updateSources(
              (entries) => {
                if (method === "source.order") {
                  if (
                    !Array.isArray(values.ids) ||
                    values.ids.length !== entries.length ||
                    new Set(values.ids).size !== entries.length ||
                    values.ids.some(
                      (id) => !entries.some((entry) => entry.id === id),
                    )
                  )
                    throw new InputError("error.orderChanged");
                  return values.ids.map((id) =>
                    entries.find((entry) => entry.id === id),
                  );
                }
                const row = sourceRow({ entries }, rowId);
                if (method === "source.delete")
                  return entries.filter((entry) => entry.id !== row.id);
                if (method === "source.toggle") row.enabled = !row.enabled;
                else {
                  if (typeof values.name !== "string" || !values.name.trim())
                    throw new InputError("error.nameRequired");
                  row.name = values.name;
                }
                return entries;
              },
              expected,
              authorize,
            );
            return warning ? { value: { saved: true }, warning } : {};
          }
          case "text.open":
            return dialog(
              t("preview.title"),
              [{ ...field("text", t("speech.text")), initialFocus: true }],
              { text: "" },
              { id: "text.preview", title: t("preview.show") },
              rev,
            );
          case "text.preview": {
            const plan = localPlan(values.text),
              p = plan.startPolicy;
            const start =
              p.mode === "first"
                ? t("preview.first")
                : p.mode === "all"
                  ? t("preview.all")
                  : p.mode === "count"
                    ? t("preview.count", { count: Math.min(p.count, plan.segments.length) })
                    : t("preview.delay", { seconds: p.seconds });
            return dialog(
              t("preview.title"),
              [
                field("text", t("speech.text")),
                {
                  ...field("replaced", t("preview.replaced"), true),
                  description:
                    t("preview.replacedHint"),
                },
                field("segments", t("preview.segments", { count: plan.segments.length }), true),
                field("start", t("settingSections.playback.title"), true),
              ],
              {
                text: values.text,
                replaced: plan.text,
                start,
                segments: plan.segments
                  .map((part, i) => `${i + 1}. ${part}`)
                  .join("\n\n"),
              },
              { id: "text.preview", title: t("preview.refresh") },
              rev,
            );
          }
          case "audition.open": {
            const { connections } = await context.appdock.call(
              "tts.connections.list",
              {},
            );
            signal.throwIfAborted();
            return auditionDialog(connections, {}, rev);
          }
          case "audition.speak": {
            const connectionId = values.connectionId ?? "";
            if (typeof connectionId !== "string")
              throw new InputError("error.selectConnection");
            const { connections } = await context.appdock.call(
              "tts.connections.list",
              {},
            );
            if (!connections.length)
              throw new InputError(
                "error.addConnection",
              );
            if (
              connectionId &&
              !connections.some(({ id }) => id === connectionId)
            )
              throw new InputError(
                "error.missingConnection",
              );
            await dictionaries.ready();
            await authorize();
            signal.throwIfAborted();
            const plan = localPlan(values.text);
            const reply = auditionDialog(
              connections,
              values,
              dictionaries.snapshot?.revision ?? rev,
            );
            await context.appdock.call("tts.sequences.speak", {
              segments: plan.segments,
              startPolicy: plan.startPolicy,
              ...(connectionId ? { connectionId } : {}),
            });
            return { ...reply, feedback: t("audition.accepted") };
          }
          default:
            throw new InputError("error.missingAction");
        }
      } catch (error) {
        if (error.code === "CONFLICT") {
          await reload();
          throw error;
        }
        if (error instanceof InputError)
          return { issue: { kind: "validation", message: errorMessage(error) } };
        if (
          error instanceof TypeError &&
          ["csv.open", "source.import", "source.replace"].includes(
            request.method,
          )
        )
          return {
            issue: {
              kind: "validation",
              message: t("error.utf8Csv"),
            },
          };
        throw error;
      }
    }),
  };
}
module.exports = { ...createExtension(), createExtension };
