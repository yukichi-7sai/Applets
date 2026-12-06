import { text } from "./history-text.js";

/** History-owned UI. Changes here do not synchronize with the host gallery. */
export const historyGallerySize = {
  min: 180,
  max: 360,
  step: 20,
  initial: 260,
};
function validGalleryWidth(value) {
  return (
    Number.isInteger(value) &&
    value >= historyGallerySize.min &&
    value <= historyGallerySize.max &&
    (value - historyGallerySize.min) % historyGallerySize.step === 0
  );
}

const element = (tag, className, text = "") => {
  const node = document.createElement(tag);
  node.className = className;
  node.textContent = text;
  return node;
};

const safeImage = (source) =>
  /^(data:image\/(?:png|jpeg|webp);base64,|blob:|appdock:\/\/page-images\/)/.test(
    source,
  );
/** Keyed DOM updates preserve focused controls, decoded images and the visible anchor. */
export function mountHistoryGallery(container, options) {
  container.classList.add("ad-gallery");
  const cards = new Map();
  let model = {
    items: [],
    cardWidth: historyGallerySize.initial,
    fit: "cover",
    empty: "",
  };
  let disposed = false,
    active = 0,
    frame = 0;
  const empty = element("p", "ad-gallery-empty");
  const wantedEdge = (card) => {
    const width = card.button.getBoundingClientRect().width || model.cardWidth;
    return (
      [512, 1024, 2048].find((v) => v >= width * window.devicePixelRatio) ??
      2048
    );
  };
  const clearCardImage = (card) => {
    card.request?.abort();
    card.image.removeAttribute("src");
    card.edge = 0;
    card.requested = 0;
  };
  const loadCard = (card, edge) => {
    const request = new AbortController();
    card.request = request;
    card.requested = edge;
    active++;
    card.status.textContent = card.image.hasAttribute("src")
      ? ""
      : text("history.image.loading");
    void options
      .image(card.item.assetId, edge, request.signal)
      .then(async (source) => {
        request.signal.throwIfAborted();
        // Only image URLs supplied by the adapter; never interpret markup.
        if (!safeImage(source)) throw Error(text("history.image.loadFailed"));
        const decoded = new Image();
        decoded.src = source;
        await decoded.decode();
        request.signal.throwIfAborted();
        card.image.src = source;
        card.edge = edge;
        card.status.textContent = "";
      })
      .catch((error) => {
        if (!request.signal.aborted && error.name !== "AbortError")
          card.status.textContent = text("history.image.loadFailed");
      })
      .finally(() => {
        active--;
        card.request = undefined;
        schedule();
      });
  };
  const pump = () => {
    if (disposed) return;
    // Keep one of the three slots available when only prefetch work is queued.
    for (const onScreen of [true, false]) {
      const capacity = onScreen ? 3 : 2;
      for (const card of cards.values()) {
        if (active >= capacity) break;
        if (
          !card.near ||
          card.onScreen !== onScreen ||
          card.request ||
          card.item.state !== "ready" ||
          !card.item.assetId
        )
          continue;
        const edge = wantedEdge(card);
        if (card.edge < edge && card.requested < edge) loadCard(card, edge);
      }
    }
  };
  const schedule = () => {
    if (disposed || frame) return;
    frame = requestAnimationFrame(() => {
      frame = 0;
      pump();
    });
  };
  const viewport = new IntersectionObserver(
    (entries) => {
      for (const entry of entries) {
        const card = cards.get(entry.target.dataset.imageId);
        if (card?.node === entry.target) card.onScreen = entry.isIntersecting;
      }
      schedule();
    },
    { root: options.scrollElement },
  );
  const nearby = new IntersectionObserver(
    (entries) => {
      for (const entry of entries) {
        const card = cards.get(entry.target.dataset.imageId);
        if (card?.node !== entry.target) continue;
        card.near = entry.isIntersecting;
        if (!card.near) clearCardImage(card);
      }
      schedule();
    },
    { root: options.scrollElement, rootMargin: "300px" },
  );
  const resize = new ResizeObserver(schedule);
  resize.observe(container);
  const anchor = () => {
    const top = options.scrollElement.getBoundingClientRect().top;
    for (const child of container.children) {
      const card = cards.get(child.dataset.imageId);
      if (!card) continue;
      const r = card.node.getBoundingClientRect();
      if (r.bottom > top) return { id: card.item.id, offset: r.top - top };
    }
  };
  const restore = (value) => {
    if (!value) return;
    const card = cards.get(value.id);
    if (card)
      options.scrollElement.scrollTop +=
        card.node.getBoundingClientRect().top -
        options.scrollElement.getBoundingClientRect().top -
        value.offset;
  };
  const reveal = (id) => {
    const card = cards.get(id);
    if (!card) return false;
    card.node.scrollIntoView({
      block: "nearest",
      inline: "nearest",
      behavior: "instant",
    });
    return true;
  };
  const create = (item) => {
    const node = element("article", "ad-gallery-card");
    node.tabIndex = -1;
    node.dataset.imageId = item.id;
    const button = element("button", "ad-gallery-image");
    button.type = "button";
    const image = element("img", "");
    image.draggable = false;
    image.alt = "";
    image.decoding = "async";
    const status = element("span", "ad-gallery-status");
    button.append(image, status);
    const body = element("div", "ad-gallery-body");
    const title = element("h3", "ad-gallery-title"),
      detail = element("p", "ad-gallery-detail");
    const labels = element("div", "ad-gallery-labels"),
      actions = element("div", "ad-gallery-actions");
    body.append(title, detail, labels);
    node.append(button, body, actions);
    const card = {
      node,
      button,
      image,
      status,
      title,
      detail,
      labels,
      actions,
      item,
      near: false,
      onScreen: false,
      edge: 0,
      requested: 0,
      request: undefined,
    };
    button.onclick = () => options.activate(card.item.id);
    node.addEventListener("click", () => options.select?.(card.item.id), true);
    viewport.observe(node);
    nearby.observe(node);
    return card;
  };
  return {
    anchor,
    restore,
    reveal,
    focus(id) {
      const card = cards.get(id);
      if (!card) return false;
      reveal(id);
      (card.button.disabled ? card.node : card.button).focus({
        preventScroll: true,
      });
      return true;
    },
    setModel(next) {
      if (disposed) return;
      const saved = anchor();
      const previousOrder = [...container.children]
        .map((child) => child.dataset.imageId)
        .filter((id) => !!id);
      model = next;
      container.style.setProperty(
        "--ad-gallery-width",
        `${validGalleryWidth(next.cardWidth) ? next.cardWidth : historyGallerySize.initial}px`,
      );
      container.dataset.fit = next.fit;
      container.dataset.compact = String(next.cardWidth < 180);
      const ids = new Set(next.items.map((i) => i.id));
      for (const [id, card] of cards)
        if (!ids.has(id)) {
          clearCardImage(card);
          viewport.unobserve(card.node);
          nearby.unobserve(card.node);
          card.node.remove();
          cards.delete(id);
        }
      next.items.forEach((item, index) => {
        const card = cards.get(item.id) ?? create(item);
        cards.set(item.id, card);
        if (card.item.assetId !== item.assetId) clearCardImage(card);
        card.item = item;
        if (item.selected) card.node.setAttribute("aria-current", "true");
        else card.node.removeAttribute("aria-current");
        card.button.setAttribute(
          "aria-label",
          text("history.image.zoom", { title: item.title }),
        );
        card.button.disabled =
          item.selectable === false || item.state !== "ready";
        card.node.title = item.description ?? item.title;
        card.title.textContent = item.title;
        card.title.title = item.title;
        card.detail.textContent = item.detail;
        const tags = item.labels.slice(0, 2);
        if (item.labels.length > 2)
          tags.push(
            text("history.image.more", { count: item.labels.length - 2 }),
          );
        if (card.labels.dataset.signature !== JSON.stringify(tags)) {
          card.labels.replaceChildren(
            ...tags.map((v) => element("span", "ad-gallery-tag", v)),
          );
          card.labels.dataset.signature = JSON.stringify(tags);
        }
        if (item.state === "error" || item.state === "missing")
          clearCardImage(card);
        if (item.state !== "ready")
          card.status.textContent = {
            missing: text("history.image.pending"),
            error: text("history.image.loadFailed"),
            loading: text("history.image.loading"),
          }[item.state];
        else if (card.edge) card.status.textContent = "";
        else if (card.request && !card.request.signal.aborted)
          card.status.textContent = text("history.image.loading");
        for (const old of [...card.actions.children])
          if (!item.actions.some((a) => a.id === old.dataset.action))
            old.remove();
        item.actions.forEach((action) => {
          let control = [...card.actions.querySelectorAll("button")].find(
            (b) => b.dataset.action === action.id,
          );
          if (!control) {
            control = element("button", "ad-gallery-action");
            control.type = "button";
            control.dataset.action = action.id;
            control.onclick = () => options.action(card.item.id, action.id);
            card.actions.append(control);
          }
          control.textContent = action.title;
          control.disabled = !!action.disabled;
        });
        // Avoid moving already ordered DOM nodes (moving the focused node loses focus).
        if (container.children[index] !== card.node)
          container.insertBefore(card.node, container.children[index] ?? null);
      });
      empty.textContent = next.empty;
      if (!next.items.length) container.append(empty);
      else empty.remove();
      if (saved && !cards.has(saved.id)) {
        const index = previousOrder.indexOf(saved.id);
        const replacement =
          previousOrder.slice(index + 1).find((id) => cards.has(id)) ??
          previousOrder
            .slice(0, index)
            .reverse()
            .find((id) => cards.has(id));
        if (replacement) saved.id = replacement;
      }
      restore(saved);
      schedule();
    },
    dispose() {
      disposed = true;
      cancelAnimationFrame(frame);
      viewport.disconnect();
      nearby.disconnect();
      resize.disconnect();
      for (const card of cards.values()) clearCardImage(card);
      cards.clear();
      container.replaceChildren();
      container.classList.remove("ad-gallery");
    },
  };
}
export function mountHistorySizeControl(container, options) {
  const label = element("label", "ad-gallery-size");
  const title = document.createTextNode("");
  const small = element("span", ""),
    large = element("span", "");
  const input = element("input", "");
  input.type = "range";
  input.min = String(historyGallerySize.min);
  input.max = String(historyGallerySize.max);
  input.step = String(historyGallerySize.step);
  let committed = options.value;
  const describeValue = (value) => {
    input.setAttribute(
      "aria-valuetext",
      text(
        value === historyGallerySize.initial
          ? "history.size.value.standard"
          : value < historyGallerySize.initial
            ? "history.size.value.smaller"
            : "history.size.value.larger",
        { value },
      ),
    );
  };
  const setValue = (value) => {
    input.value = String(value);
    describeValue(value);
  };
  const localize = () => {
    title.data = text("history.size.label");
    input.setAttribute("aria-label", title.data);
    small.textContent = text("history.size.small");
    large.textContent = text("history.size.large");
    describeValue(Number(input.value));
  };
  const commit = () => {
    const value = Number(input.value);
    if (committed !== value) {
      committed = value;
      options.commit(value);
    }
  };
  input.oninput = () => {
    setValue(Number(input.value));
    options.change(Number(input.value));
  };
  input.onchange = () => {
    if (!dragging && !keyDown) commit();
  };
  let dragging = false,
    keyDown = false;
  input.onpointerdown = () => {
    dragging = true;
  };
  const pointerEnd = () => {
    if (dragging) {
      dragging = false;
      commit();
    }
  };
  window.addEventListener("pointerup", pointerEnd);
  window.addEventListener("pointercancel", pointerEnd);
  input.onkeydown = (e) => {
    if (
      [
        "ArrowLeft",
        "ArrowRight",
        "ArrowUp",
        "ArrowDown",
        "Home",
        "End",
        "PageUp",
        "PageDown",
      ].includes(e.key)
    )
      keyDown = true;
  };
  input.onkeyup = () => {
    keyDown = false;
    commit();
  };
  input.onblur = () => {
    dragging = false;
    keyDown = false;
    commit();
  };
  setValue(options.value);
  localize();
  label.append(title, small, input, large);
  container.append(label);
  return {
    localize,
    setValue(value) {
      if (!dragging && !keyDown) {
        committed = value;
        setValue(value);
      }
    },
    dispose() {
      window.removeEventListener("pointerup", pointerEnd);
      window.removeEventListener("pointercancel", pointerEnd);
      label.remove();
    },
  };
}

/** Preview content only: the adapter owns the dialog, source authorization and focus. */
export function mountHistoryPreview(container, options) {
  container.classList.add("ad-gallery-preview");
  container.tabIndex = -1;
  const stage = element("div", "ad-gallery-preview-stage");
  const picture = element("img", "");
  picture.draggable = false;
  const status = element("p", "ad-gallery-preview-status");
  status.setAttribute("role", "status");
  const detail = element("p", "ad-gallery-preview-detail");
  const labels = element("p", "ad-gallery-preview-labels");
  stage.append(picture, status);
  const controls = [-1, 1].map((direction) => {
    const button = element(
      "button",
      `ad-gallery-preview-nav ${direction < 0 ? "previous" : "next"}`,
      direction < 0 ? "‹" : "›",
    );
    button.type = "button";
    let press;
    button.addEventListener("pointerdown", (event) => {
      press = { x: event.clientX, y: event.clientY, moved: false };
    });
    button.addEventListener("pointermove", (event) => {
      if (
        press &&
        Math.hypot(event.clientX - press.x, event.clientY - press.y) > 6
      )
        press.moved = true;
    });
    button.addEventListener("pointercancel", () => {
      press = undefined;
    });
    button.addEventListener("click", (event) => {
      if (event.detail === 0 || (press && !press.moved))
        options.navigate?.(direction);
      press = undefined;
    });
    stage.append(button);
    return button;
  });
  container.append(stage, detail, labels);
  let request,
    previous = "",
    disposed = false,
    statusKey = "";
  const setStatus = (key = "") => {
    statusKey = key;
    status.textContent = key ? text(key) : "";
  };
  const localize = () => {
    controls[0].setAttribute("aria-label", text("history.image.previous"));
    controls[1].setAttribute("aria-label", text("history.image.next"));
    controls[0].title = text("history.image.previousShortcut");
    controls[1].title = text("history.image.nextShortcut");
    setStatus(statusKey);
  };
  localize();
  return {
    localize,
    setModel(model) {
      const focused = controls.find(
        (control) => control === document.activeElement,
      );
      controls[0].disabled = !model.canPrevious;
      controls[1].disabled = !model.canNext;
      if (focused?.disabled)
        (controls.find((control) => !control.disabled) ?? container).focus({
          preventScroll: true,
        });
      picture.alt = model.title;
      detail.textContent = model.detail;
      labels.textContent = model.labels.join(" / ");
      const key = `${model.assetId}:${model.state}`;
      if (key === previous || disposed) return;
      previous = key;
      request?.abort();
      picture.removeAttribute("src");
      setStatus(
        model.state === "missing"
          ? "history.image.missing"
          : model.state === "error"
            ? "history.image.loadFailed"
            : "history.image.loading",
      );
      if (model.state !== "ready") return;
      const current = new AbortController();
      request = current;
      void options
        .image(model.assetId, undefined, current.signal)
        .then(async (source) => {
          current.signal.throwIfAborted();
          if (!safeImage(source)) throw Error("Unsupported image URL");
          const decoded = new Image();
          decoded.src = source;
          await decoded.decode();
          current.signal.throwIfAborted();
          picture.src = source;
          setStatus();
        })
        .catch((error) => {
          if (!current.signal.aborted && error.name !== "AbortError")
            setStatus("history.image.loadFailed");
        });
    },
    dispose() {
      disposed = true;
      request?.abort();
      picture.removeAttribute("src");
      container.replaceChildren();
      container.classList.remove("ad-gallery-preview");
    },
  };
}
