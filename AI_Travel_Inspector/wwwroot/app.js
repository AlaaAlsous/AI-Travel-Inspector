const documents = [];
let currentPlan = null;
// Changes when another trip is shown, so a late answer never ends up in the wrong chat.
let viewId = 0;
let isBuilding = false;
const MAX_FILE_SIZE_BYTES = 20 * 1024 * 1024;

const TRASH_ICON = `<svg class="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 6h18" /><path d="M8 6V4h8v2" /><path d="M19 6l-1 14H6L5 6" /><path d="M10 11v6M14 11v6" /></svg>`;

const fileInput = document.getElementById("fileInput");
const dropzone = document.getElementById("dropzone");
const dropzoneText = document.getElementById("dropzoneText");

fileInput.addEventListener("change", () => {
  if (fileInput.files.length) {
    dropzoneText.textContent =
      fileInput.files.length === 1
        ? fileInput.files[0].name
        : `${fileInput.files.length} files selected`;
  }
});

dropzone.addEventListener("dragover", (e) => {
  e.preventDefault();
  dropzone.classList.add("dragover");
});

dropzone.addEventListener("dragleave", (e) => {
  e.preventDefault();
  dropzone.classList.remove("dragover");
});

dropzone.addEventListener("drop", (e) => {
  e.preventDefault();
  dropzone.classList.remove("dragover");
  if (e.dataTransfer.files.length) {
    fileInput.files = e.dataTransfer.files;
    dropzoneText.textContent =
      e.dataTransfer.files.length === 1
        ? e.dataTransfer.files[0].name
        : `${e.dataTransfer.files.length} files selected`;
  }
});

async function analyze() {
  const btn = document.getElementById("analyzeBtn");

  if (!fileInput.files.length) {
    setStatus("Select a file first.", true);
    return;
  }

  const files = [...fileInput.files];
  if (files.some((file) => file.size > MAX_FILE_SIZE_BYTES)) {
    setStatus("Files must be 20 MB or smaller.", true);
    return;
  }

  btn.disabled = true;

  for (const file of files) {
    const formData = new FormData();
    formData.append("file", file);

    setStatus(`⏳ Extracting "${file.name}"...`, false);

    try {
      const response = await apiFetch("/api/analyze", {
        method: "POST",
        body: formData,
      });
      let data;
      try {
        data = await response.json();
      } catch {
        throw new Error("Unexpected server response.");
      }
      if (!response.ok)
        throw new Error(data.error || data.detail || "Extraction failed.");
      documents.push(data);
    } catch (err) {
      setStatus("❌ " + err.message, true);
      btn.disabled = false;
      fileInput.value = "";
      dropzoneText.textContent = "Choose files or drag them here";
      return;
    }
  }

  renderDocuments();
  setStatus(`✅ Extracted ${documents.length} document(s).`, false);
  btn.disabled = false;
  fileInput.value = "";
  dropzoneText.textContent = "Choose files or drag them here";
}

function renderDocuments() {
  const card = document.getElementById("documentsCard");
  const list = document.getElementById("documentList");
  const btn = document.getElementById("planBtn");

  card.hidden = documents.length === 0;
  list.innerHTML = "";

  documents.forEach((doc, i) => {
    const li = document.createElement("li");
    li.className = "document-item";

    const info = document.createElement("div");
    info.className = "document-info";

    const name = document.createElement("span");
    name.className = "document-name";
    name.textContent = `📄 ${doc.fileName}`;

    const meta = document.createElement("span");
    meta.className = "document-meta";
    meta.textContent = `${doc.pageCount} page(s) · ${doc.text.length} chars`;

    info.append(name, meta);

    const remove = document.createElement("button");
    remove.className = "trip-delete";
    remove.innerHTML = TRASH_ICON;
    remove.title = "Remove Document";
    remove.addEventListener("click", () => {
      documents.splice(i, 1);
      renderDocuments();
    });

    li.append(info, remove);
    list.appendChild(li);
  });

  const hint = document.getElementById("documentsHint");
  hint.hidden = !isIdea(currentPlan);
  hint.textContent = hint.hidden
    ? ""
    : `The files are added to "${currentPlan.title}", and its chat is kept. Choose New Trip for a separate trip.`;

  btn.disabled = isBuilding || documents.length === 0;
}

function isIdea(plan) {
  return !!plan && !plan.documents?.length && !plan.segments?.length;
}

async function buildPlan() {
  const sent = [...documents];
  const startedFrom = viewId;

  isBuilding = true;
  renderDocuments();
  setStatus("✨ Asking the AI to summarize your trip...", false);

  const idea = isIdea(currentPlan) ? currentPlan : null;

  try {
    const response = await apiFetch(idea ? `/api/travel/${idea.id}` : "/api/travel", {
      method: idea ? "PUT" : "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ documents: sent, addToExisting: !!idea }),
    });

    let data;
    try {
      data = await response.json();
    } catch {
      throw new Error("Unexpected server response.");
    }
    if (!response.ok)
      throw new Error(
        data.error || data.detail || "Could not build the trip plan.",
      );

    sent.forEach((doc) => {
      const index = documents.indexOf(doc);
      if (index >= 0) documents.splice(index, 1);
    });
    loadTrips();

    const isStillShown = idea
      ? currentPlan?.id === idea.id
      : viewId === startedFrom;
    if (!isStillShown) {
      setStatus("✅ Your trip is ready under Saved Trips!", false);
      return;
    }

    currentPlan = data;
    renderPlan(data);
    setStatus("✅ Your trip is ready!", false);
    document.getElementById("planCard").scrollIntoView({ behavior: "smooth" });
  } catch (err) {
    setStatus("❌ " + err.message, true);
  } finally {
    isBuilding = false;
    renderDocuments();
  }
}

function startNewTrip() {
  document.getElementById("chatStatus").textContent = "";
  viewId++;
  currentPlan = null;
  document.getElementById("planCard").hidden = true;
  document.getElementById("editCard").hidden = true;
  renderChat([]);
  renderDocuments();
}

function renderChat(history) {
  const planning = !currentPlan || isIdea(currentPlan);
  document.getElementById("appLayout").classList.toggle("planning", planning);
  renderChatTitle();
  document.getElementById("chatIntro").hidden = !!currentPlan;
  document.getElementById("clearChatBtn").hidden = !currentPlan;
  document.getElementById("chatInput").placeholder = currentPlan
    ? "Ask something about your trip..."
    : "A warm week in March for two, from Stockholm...";
  document.getElementById("chatMessages").innerHTML = "";
  history.forEach((m) => appendChat(m.role, m.content, m.bookings));
}

function isChatOpen() {
  return document.getElementById("chatCard").classList.contains("full");
}

function renderChatTitle() {
  const title = isChatOpen() && currentPlan?.title;
  document.getElementById("chatTitle").textContent =
    title || (currentPlan ? "Chat With The Agent" : "Plan A New Trip");
}

function setChatOpen(open) {
  const card = document.getElementById("chatCard");
  card.classList.toggle("full", open);
  document.body.classList.toggle("chat-open", open);
  document
    .querySelectorAll(".topbar, .col-left, #planCard, #editCard, #emailCard")
    .forEach((element) => (element.inert = open));
  if (open) card.classList.remove("collapsed");
  document.getElementById("chatStatus").textContent = "";

  renderChatTitle();
  fitChatInput();
  scrollToLastMessage();
}

// The page history gets a step, so the back button of a phone closes the chat and not the app.
function openChat() {
  if (isChatOpen()) return;
  history.pushState({ chat: true }, "");
  setChatOpen(true);
  chatInput.focus({ preventScroll: true });
}

function closeChat() {
  if (history.state?.chat) history.back();
  else setChatOpen(false);
}

function fitChatInput() {
  chatInput.style.height = "auto";
  const border = chatInput.offsetHeight - chatInput.clientHeight;
  chatInput.style.height = `${chatInput.scrollHeight + border}px`;
}

// The keyboard of a phone covers the page without making it smaller.
function fitChatToScreen() {
  const { height, offsetTop, scale } = window.visualViewport;
  // Zooming in makes the visible part smaller too, but then the chat must keep its size.
  if (scale > 1.01) return;
  const style = document.documentElement.style;
  style.setProperty("--chat-height", `${height}px`);
  style.setProperty("--chat-top", `${offsetTop}px`);
}

function renderPlan(plan) {
  viewId++;
  const card = document.getElementById("planCard");
  card.hidden = false;

  document.getElementById("planTitle").textContent =
    `${plan.title || "Your trip"}`;

  const metaParts = [];
  if (plan.destination) metaParts.push(`📍 ${plan.destination}`);
  if (plan.startDate || plan.endDate) {
    metaParts.push(
      `📅 ${formatDate(plan.startDate)} → ${formatDate(plan.endDate)}`,
    );
  }
  document.getElementById("planMeta").textContent = metaParts.join("   ·   ");

  const travelers = document.getElementById("travelersList");
  travelers.innerHTML = "";
  (plan.travelers || []).forEach((t) => {
    const chip = document.createElement("span");
    chip.className = "chip";
    chip.textContent = `👤 ${t}`;
    travelers.appendChild(chip);
  });
  travelers.hidden = !(plan.travelers && plan.travelers.length);

  document.getElementById("planSummary").textContent = isIdea(plan)
    ? "Nothing booked yet. Keep planning in the chat, and add your booking files when you have them."
    : plan.summary || "";

  const segments = document.getElementById("segmentsList");
  segments.innerHTML = "";
  (plan.segments || []).forEach(renderSegment);

  document.getElementById("deletePlanBtn").onclick = () =>
    deleteTrip(plan.id, plan.title);

  document.getElementById("editCard").hidden = true;

  renderChat(plan.chatHistory || []);
  renderDocuments();
}

const SEGMENT_EMOJI = {
  Flight: "✈️",
  Hotel: "🏨",
  Activity: "🎫",
  Transport: "🚆",
  Other: "📍",
};

function renderSegment(seg) {
  const container = document.getElementById("segmentsList");

  const item = document.createElement("div");
  item.className = "segment";

  const body = document.createElement("div");
  body.className = "segment-body";

  const emoji = document.createElement("span");
  emoji.className = "segment-emoji";
  emoji.textContent = SEGMENT_EMOJI[seg.type] || "📍";

  const title = document.createElement("div");
  title.className = "segment-title";
  title.textContent = seg.title || seg.type || "Item";

  body.appendChild(title);
  item.append(emoji, body);

  const metaParts = [];
  if (seg.start) metaParts.push(formatDateTime(seg.start));
  if (seg.end) metaParts.push("→ " + formatDateTime(seg.end));
  if (seg.location) metaParts.push("📍 " + seg.location);
  if (seg.reference) metaParts.push("🔖 " + seg.reference);

  if (metaParts.length) {
    const meta = document.createElement("div");
    meta.className = "segment-meta";
    metaParts.forEach((part) => {
      const span = document.createElement("span");
      span.textContent = part;
      meta.appendChild(span);
    });
    body.appendChild(meta);
  }

  if (seg.details) {
    const details = document.createElement("div");
    details.className = "segment-details";
    details.textContent = seg.details;
    body.appendChild(details);
  }

  container.appendChild(item);
}

const chatForm = document.getElementById("chatForm");
const chatInput = document.getElementById("chatInput");
const hasKeyboard = matchMedia("(hover: hover) and (pointer: fine)");

chatForm.addEventListener("submit", sendChat);
chatInput.addEventListener("click", openChat);
chatInput.addEventListener("input", () => {
  openChat();
  fitChatInput();
});
chatInput.addEventListener("keydown", (event) => {
  // On a phone the enter key makes a new line, and the button sends.
  if (
    event.key !== "Enter" ||
    event.shiftKey ||
    event.isComposing ||
    !hasKeyboard.matches
  )
    return;
  event.preventDefault();
  chatForm.requestSubmit();
});
document.getElementById("chatOpenBtn").addEventListener("click", openChat);
document.getElementById("chatCloseBtn").addEventListener("click", closeChat);
document.getElementById("chatNewBtn").addEventListener("click", () => {
  startNewTrip();
  chatInput.focus({ preventScroll: true });
});
document.addEventListener("keydown", (event) => {
  if (
    event.key === "Escape" &&
    isChatOpen() &&
    document.getElementById("modalOverlay").hidden
  )
    closeChat();
});
window.addEventListener("popstate", (event) => {
  const isLoggedIn = !document.getElementById("appLayout").hidden;
  setChatOpen(isLoggedIn && !!event.state?.chat);
});
window.addEventListener("resize", fitChatInput);
if (window.visualViewport) {
  visualViewport.addEventListener("resize", fitChatToScreen);
  visualViewport.addEventListener("scroll", fitChatToScreen);
  fitChatToScreen();
}

document.getElementById("clearChatBtn").addEventListener("click", clearChat);

let editDocuments = [];

function startEdit() {
  if (!currentPlan) return;

  editDocuments = [...(currentPlan.documents || [])];
  renderEditDocuments();

  document.getElementById("editStatus").textContent = "";
  document.getElementById("editDropzoneText").textContent = "Add more files…";

  document.getElementById("planCard").hidden = true;
  document.getElementById("editCard").hidden = false;
  document.getElementById("editCard").scrollIntoView({ behavior: "smooth" });
}

function cancelEdit() {
  document.getElementById("editCard").hidden = true;

  if (currentPlan) {
    renderPlan(currentPlan);
  }
}

function renderEditDocuments() {
  const list = document.getElementById("editDocumentList");
  list.innerHTML = "";

  if (!editDocuments.length) {
    const li = document.createElement("li");
    li.className = "empty";
    li.textContent = "No files. Add at least one booking.";
    list.appendChild(li);
    return;
  }

  editDocuments.forEach((doc, i) => {
    const li = document.createElement("li");
    li.className = "document-item";

    const info = document.createElement("div");
    info.className = "document-info";

    const name = document.createElement("span");
    name.className = "document-name";
    name.textContent = `📄 ${doc.fileName}`;

    const meta = document.createElement("span");
    meta.className = "document-meta";
    meta.textContent = `${doc.pageCount} page(s) · ${doc.text.length} chars`;

    info.append(name, meta);

    const remove = document.createElement("button");
    remove.className = "trip-delete";
    remove.innerHTML = TRASH_ICON;
    remove.title = "Remove file";
    remove.addEventListener("click", () => {
      editDocuments.splice(i, 1);
      renderEditDocuments();
    });

    li.append(info, remove);
    list.appendChild(li);
  });
}

async function addEditFiles() {
  const input = document.getElementById("editFileInput");
  const dropzoneText = document.getElementById("editDropzoneText");
  const status = document.getElementById("editStatus");
  const btn = document.getElementById("editAddBtn");

  if (!input.files.length) {
    status.classList.add("error");
    status.textContent = "Select a file first.";
    return;
  }

  const files = [...input.files];
  if (files.some((file) => file.size > MAX_FILE_SIZE_BYTES)) {
    status.classList.add("error");
    status.textContent = "Files must be 20 MB or smaller.";
    return;
  }

  btn.disabled = true;

  for (const file of files) {
    const formData = new FormData();
    formData.append("file", file);

    status.classList.remove("error");
    status.textContent = `⏳ Extracting "${file.name}"...`;

    try {
      const response = await apiFetch("/api/analyze", {
        method: "POST",
        body: formData,
      });
      let data;
      try {
        data = await response.json();
      } catch {
        throw new Error("Unexpected server response.");
      }
      if (!response.ok)
        throw new Error(data.error || data.detail || "Extraction failed.");
      editDocuments.push(data);
    } catch (err) {
      status.classList.add("error");
      status.textContent = "❌ " + err.message;
      btn.disabled = false;
      input.value = "";
      dropzoneText.textContent = "Add more files…";
      return;
    }
  }

  renderEditDocuments();
  status.classList.remove("error");
  status.textContent = `✅ Added ${files.length} file(s).`;
  btn.disabled = false;
  input.value = "";
  dropzoneText.textContent = "Add more files…";
}

async function saveEdit() {
  if (!currentPlan) return;
  const tripId = currentPlan.id;

  const status = document.getElementById("editStatus");
  const btn = document.getElementById("editSaveBtn");

  if (!editDocuments.length) {
    status.classList.add("error");
    status.textContent = "Add at least one file.";
    return;
  }

  btn.disabled = true;
  status.classList.remove("error");
  status.textContent = "✨ Rebuilding the plan with the AI...";

  try {
    const response = await apiFetch(`/api/travel/${tripId}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ documents: editDocuments }),
    });

    let data;
    try {
      data = await response.json();
    } catch {
      throw new Error("Unexpected server response.");
    }
    if (!response.ok)
      throw new Error(
        data.error || data.detail || "Could not rebuild the plan.",
      );

    loadTrips();
    if (currentPlan?.id !== tripId) {
      setStatus("✅ Your trip is updated under Saved Trips!", false);
      return;
    }

    currentPlan = data;
    document.getElementById("editCard").hidden = true;
    renderPlan(data);
  } catch (err) {
    status.classList.add("error");
    status.textContent = "❌ " + err.message;
  } finally {
    btn.disabled = false;
  }
}

const editFileInput = document.getElementById("editFileInput");
editFileInput.addEventListener("change", () => {
  const text = document.getElementById("editDropzoneText");
  text.textContent =
    editFileInput.files.length === 0
      ? "Add more files…"
      : editFileInput.files.length === 1
        ? editFileInput.files[0].name
        : `${editFileInput.files.length} files selected`;
});

document.getElementById("editPlanBtn").addEventListener("click", startEdit);
document.getElementById("editCancelBtn").addEventListener("click", cancelEdit);
document.getElementById("editAddBtn").addEventListener("click", addEditFiles);
document.getElementById("editSaveBtn").addEventListener("click", saveEdit);

async function sendChat(e) {
  e.preventDefault();

  const input = chatInput;
  const sendBtn = document.getElementById("chatSendBtn");
  const message = input.value.trim();

  if (!message) return;

  const plan = currentPlan;
  const sentFrom = viewId;
  const isStillShown = () =>
    plan ? currentPlan?.id === plan.id : viewId === sentFrom;
  appendChat("user", message);
  const waiting = appendWaiting();
  document.getElementById("chatStatus").textContent = "";
  input.value = "";
  fitChatInput();
  input.disabled = true;
  sendBtn.disabled = true;

  try {
    const url = plan ? `/api/travel/${plan.id}/chat` : "/api/travel/chat";
    const response = await apiFetch(url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ message }),
    });

    let data;
    try {
      data = await response.json();
    } catch {
      throw new Error("Unexpected response.");
    }
    if (!response.ok)
      throw new Error(data.error || data.detail || "Chat failed.");

    if (!plan) loadTrips();
    if (!isStillShown()) return;

    if (plan) {
      currentPlan.chatHistory = data.history;
      renderChat(data.history);
    } else {
      currentPlan = data;
      renderPlan(data);
    }
  } catch (err) {
    waiting.remove();
    if (isStillShown()) {
      appendChat("assistant", "❌ " + err.message);
      input.value = message;
    } else setStatus(`❌ Your question "${message}" failed: ${err.message}`, true);
  } finally {
    input.disabled = false;
    sendBtn.disabled = false;
    fitChatInput();
    // On a phone the keyboard would cover the answer.
    if (hasKeyboard.matches) input.focus({ preventScroll: true });
  }
}

const BOOKING_EMOJI = {
  ...SEGMENT_EMOJI,
  Car: "🚗",
  Restaurant: "🍽️",
  Price: "💰",
  Other: "🔎",
};

function createLink(url, className, text) {
  const link = document.createElement("a");
  link.className = className;
  link.href = url;
  link.target = "_blank";
  link.rel = "noopener noreferrer";
  link.textContent = text;
  return link;
}

function createOffer(offer, type) {
  const row = createLink(offer.url, "offer", "");
  [
    ["offer-title", offer.title],
    ["offer-price", offer.price],
    ["booking-meta", offer.details.replace(" · Back: ", "\nBack: ")],
    ["offer-site", `${type === "Price" ? "Source:" : "Book on"} ${offer.site} ↗`],
  ]
    .filter(([, text]) => text)
    .forEach(([className, text]) => {
      const part = document.createElement("span");
      part.className = className;
      part.textContent = text;
      row.appendChild(part);
    });
  return row;
}

function createBookingCard(booking) {
  const card = document.createElement("div");
  card.className = "booking";
  card.dataset.type = booking.type;

  const title = document.createElement("div");
  title.className = "booking-title";
  title.dir = "auto";
  title.textContent = `${BOOKING_EMOJI[booking.type] || "🔎"} ${booking.title}`;
  card.appendChild(title);

  const facts = [];
  if (booking.startDate)
    facts.push([booking.startDate, booking.endDate].filter(Boolean).map(formatDate).join(" → "));
  if (booking.adults)
    facts.push(booking.adults === 1 ? "1 adult" : `${booking.adults} adults`);
  if (facts.length) {
    const meta = document.createElement("div");
    meta.className = "booking-meta";
    meta.textContent = facts.join(" · ");
    card.appendChild(meta);
  }

  if (booking.priceRange) {
    const range = document.createElement("div");
    range.className = "price-range";
    range.textContent = `Prices: ${booking.priceRange}`;
    card.appendChild(range);
  }

  if (booking.offers?.length) {
    const offers = document.createElement("div");
    offers.className = "offers";
    offers.append(...booking.offers.map((offer) => createOffer(offer, booking.type)));
    card.appendChild(offers);
  }

  if (!booking.links.length) return card;

  const links = document.createElement("div");
  links.className = "booking-links";
  booking.links.forEach(({ site, url }) => {
    links.appendChild(createLink(url, "btn btn-sm", `${site} ↗`));
  });
  card.appendChild(links);
  return card;
}

function appendFormatted(parent, text) {
  const pattern = /\*\*(.+?)\*\*|\*([^\s*](?:[^*]*[^\s*])?)\*|`([^`]+)`/g;
  let end = 0;
  for (const match of text.matchAll(pattern)) {
    parent.append(text.slice(end, match.index));
    const part = document.createElement(match[1] ? "strong" : match[2] ? "em" : "code");
    part.textContent = match[1] || match[2] || match[3];
    parent.append(part);
    end = match.index + match[0].length;
  }
  parent.append(text.slice(end));
}

// Shows the headings, lists and bold text of the AI. Everything is added as text, never as HTML.
function renderAnswer(container, content) {
  let block = null;
  const add = (tag, text, parent = container) => {
    const element = document.createElement(tag);
    appendFormatted(element, text);
    parent.appendChild(element);
    return element;
  };

  content.split(/\r?\n/).forEach((rawLine) => {
    const line = rawLine.replace(/^\s*>\s?/, "");
    const heading = /^\s*(#{1,6})\s+(.+?)\s*#*$/.exec(line);
    const item = /^(\s*)(?:[-*•]|(\d{1,3})[.)])\s+(.+)$/.exec(line);

    if (!line.trim() || /^\s*([-*_])\1{2,}\s*$/.test(line)) {
      block = null;
    } else if (heading) {
      add(heading[1].length === 1 ? "h3" : "h4", heading[2]);
      block = null;
    } else if (item) {
      const tag = item[2] ? "ol" : "ul";
      if (block?.localName !== tag) block = add(tag, "");
      const li = add("li", item[3], block);
      if (item[2]) li.value = Number(item[2]);
      if (item[1].length > 1) li.className = "sub";
    } else if (block?.localName === "p") {
      block.append(document.createElement("br"));
      appendFormatted(block, line);
    } else {
      block = add("p", line);
    }
  });
}

function appendWaiting() {
  const msg = appendChat("assistant", "");
  const dots = document.createElement("div");
  dots.className = "chat-waiting";
  dots.setAttribute("role", "status");
  dots.setAttribute("aria-label", "The AI is writing");
  dots.append(...[1, 2, 3].map(() => document.createElement("span")));
  msg.firstChild.replaceChildren(dots);
  return msg;
}

function scrollToLastMessage() {
  const container = document.getElementById("chatMessages");
  const last = container.lastElementChild;
  if (!last) return;
  // Long answers are read from the start.
  container.scrollTop +=
    last.getBoundingClientRect().top - container.getBoundingClientRect().top;
}

function appendChat(role, content, bookings) {
  const container = document.getElementById("chatMessages");

  const msg = document.createElement("div");
  msg.className = `chat-msg ${role === "user" ? "user" : "assistant"}`;

  const bubble = document.createElement("div");
  bubble.className = "chat-bubble";
  const text = document.createElement("div");
  text.dir = "auto";
  text.className = "chat-text";
  if (role === "user") text.textContent = content;
  else renderAnswer(text, content);
  bubble.appendChild(text);

  (bookings || []).forEach((booking) =>
    bubble.appendChild(createBookingCard(booking)),
  );

  msg.appendChild(bubble);
  container.appendChild(msg);
  scrollToLastMessage();
  return msg;
}

async function loadTrips() {
  const list = document.getElementById("travelList");
  let trips;
  try {
    const response = await apiFetch("/api/travel");
    if (!response.ok) throw new Error("Could not load saved trips.");
    trips = await response.json();
  } catch (err) {
    list.innerHTML = "";
    const li = document.createElement("li");
    li.className = "empty";
    li.textContent = err.message || "Could not load saved trips.";
    list.appendChild(li);
    return;
  }

  list.innerHTML = "";

  if (!trips.length) {
    const li = document.createElement("li");
    li.className = "empty";
    li.textContent = "No trips saved yet.";
    list.appendChild(li);
    return;
  }

  trips
    .sort((a, b) => new Date(b.createdAt) - new Date(a.createdAt))
    .forEach((trip) => {
      const li = document.createElement("li");
      li.className = "trip-item";

      const emoji = document.createElement("span");
      emoji.className = "trip-emoji";
      emoji.textContent = isIdea(trip) ? "💬" : "✈️";

      const wrap = document.createElement("div");
      wrap.className = "trip-title-wrap";

      const title = document.createElement("div");
      title.className = "trip-title";
      title.textContent = trip.title || "Trip";

      const meta = document.createElement("div");
      meta.className = "trip-facts";
      meta.textContent = isIdea(trip) ? "Planning" : trip.destination || "";

      wrap.append(title, meta);

      const del = document.createElement("button");
      del.className = "trip-delete";
      del.innerHTML = TRASH_ICON;
      del.title = "Delete trip";
      del.addEventListener("click", (e) => {
        e.stopPropagation();
        deleteTrip(trip.id, trip.title);
      });

      li.append(emoji, wrap, del);

      li.addEventListener("click", async () => {
        const res = await apiFetch(`/api/travel/${trip.id}`);
        if (!res.ok) return;
        const plan = await res.json();
        currentPlan = plan;
        renderPlan(plan);
        document
          .getElementById("planCard")
          .scrollIntoView({ behavior: "smooth" });
      });

      list.appendChild(li);
    });
}

function togglePanel(btn) {
  const panel = btn.closest(".panel");
  const collapsed = panel.classList.toggle("collapsed");
  btn.setAttribute("aria-expanded", String(!collapsed));
}

async function clearChat() {
  document.getElementById("chatStatus").textContent = "";
  if (!currentPlan) return;

  const confirmed = await showConfirmModal(
    "Clear the chat?",
    "This removes the whole chat history for this trip. This cannot be undone.",
    "Clear",
  );
  if (!confirmed) return;

  try {
    const response = await apiFetch(`/api/travel/${currentPlan.id}/chat`, {
      method: "DELETE",
    });
    if (!response.ok) throw new Error("Could not clear the chat.");
  } catch (err) {
    setStatus("❌ " + err.message, true);
    return;
  }

  currentPlan.chatHistory = [];
  document.getElementById("chatMessages").innerHTML = "";
}

async function deleteTrip(id, title) {
  const confirmed = await showConfirmModal(
    "Delete this trip?",
    `Are you sure you want to delete "${title || "this trip"}"? This cannot be undone.`,
    "Delete",
  );
  if (!confirmed) return;

  try {
    const response = await apiFetch(`/api/travel/${id}`, { method: "DELETE" });
    if (!response.ok) throw new Error("Could not delete the trip.");
  } catch (err) {
    setStatus("❌ " + err.message, true);
    return;
  }

  if (currentPlan?.id === id) startNewTrip();
  loadTrips();
}

function showConfirmModal(title, message, confirmLabel) {
  return new Promise((resolve) => {
    const overlay = document.getElementById("modalOverlay");
    const titleEl = document.getElementById("modalTitle");
    const messageEl = document.getElementById("modalMessage");
    const cancelBtn = document.getElementById("modalCancel");
    const confirmBtn = document.getElementById("modalConfirm");

    titleEl.textContent = title;
    messageEl.textContent = message;
    confirmBtn.textContent = confirmLabel;

    overlay.hidden = false;
    requestAnimationFrame(() => overlay.classList.add("open"));
    confirmBtn.focus();

    const onKey = (event) => {
      if (event.key === "Escape") close(false);
    };

    const close = (result) => {
      overlay.classList.remove("open");
      setTimeout(() => {
        overlay.hidden = true;
      }, 180);
      cancelBtn.onclick = null;
      confirmBtn.onclick = null;
      overlay.onclick = null;
      document.removeEventListener("keydown", onKey);
      resolve(result);
    };

    cancelBtn.onclick = () => close(false);
    confirmBtn.onclick = () => close(true);
    overlay.onclick = (event) => {
      if (event.target === overlay) close(false);
    };
    document.addEventListener("keydown", onKey);
  });
}

function setStatus(msg, isError) {
  const status = document.getElementById("status");
  status.textContent = msg;
  status.classList.toggle("error", !!isError);
  // The full screen chat covers the status line of the page.
  document.getElementById("chatStatus").textContent =
    isError && isChatOpen() ? msg : "";
}

function formatDate(value) {
  if (!value) return "—";
  const dateOnly = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  const d = dateOnly
    ? new Date(
        Number(dateOnly[1]),
        Number(dateOnly[2]) - 1,
        Number(dateOnly[3]),
      )
    : new Date(value);
  return isNaN(d.getTime())
    ? value
    : d.toLocaleDateString("en-GB", {
        weekday: "short",
        day: "numeric",
        month: "short",
        year: "numeric",
      });
}

function formatDateTime(value) {
  if (!value) return "";
  const d = new Date(value);
  return isNaN(d.getTime())
    ? value
    : d.toLocaleString("en-GB", {
        weekday: "short",
        day: "numeric",
        month: "short",
        hour: "2-digit",
        minute: "2-digit",
      });
}

let isRegisterMode = false;
let registrationCodeRequired = false;
let registrationClosed = false;

async function apiFetch(url, options) {
  const response = await fetch(url, options);
  if (response.status === 401) {
    showAuth();
    throw new Error("Please log in again.");
  }
  return response;
}

function showAuth() {
  if (history.state?.chat) history.replaceState(null, "");
  setChatOpen(false);
  document.getElementById("emailCard").hidden = true;
  document.getElementById("appLayout").hidden = true;
  document.getElementById("account").hidden = true;
  document.getElementById("authCard").hidden = false;
}

function setAuthMode(registerMode) {
  isRegisterMode = registerMode;
  const label = registerMode ? "Create Account" : "Log In";
  const passwordInput = document.getElementById("authPassword");
  const usernameInput = document.getElementById("authUsername");

  document.getElementById("authEmailField").hidden = !registerMode;
  document.getElementById("authEmail").required = registerMode;
  document.getElementById("authEmail").disabled = !registerMode;
  document.getElementById("authUsernameLabel").textContent = registerMode
    ? "Username (shown in the app)"
    : "Email or username";
  usernameInput.maxLength = registerMode ? 30 : 254;
  if (registerMode && usernameInput.value.includes("@")) {
    document.getElementById("authEmail").value = usernameInput.value;
    usernameInput.value = "";
  }

  document.getElementById("authTitle").textContent = label;
  document.getElementById("authSubmitBtn").textContent = label;
  document.getElementById("authToggleBtn").textContent = registerMode
    ? "I already have an account"
    : "Create an account";
  const showClosed = registerMode && registrationClosed;
  document.getElementById("authForm").hidden = showClosed;
  document.getElementById("authStatus").textContent = showClosed
    ? "New accounts are closed right now."
    : "";

  passwordInput.autocomplete = registerMode
    ? "new-password"
    : "current-password";
  passwordInput.minLength = registerMode ? 8 : 0;

  const showCode = registerMode && registrationCodeRequired;
  document.getElementById("authCodeField").hidden = !showCode;
  document.getElementById("authCode").required = showCode;
}

async function submitAuth(event) {
  event.preventDefault();
  const btn = document.getElementById("authSubmitBtn");
  const status = document.getElementById("authStatus");

  btn.disabled = true;
  status.textContent = "";

  try {
    const response = await fetch(
      isRegisterMode ? "/api/auth/register" : "/api/auth/login",
      {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          email: document.getElementById("authEmail").value,
          username: document.getElementById("authUsername").value,
          password: document.getElementById("authPassword").value,
          code: document.getElementById("authCode").value,
        }),
      },
    );
    if (!response.ok) {
      const data = await response.json().catch(() => ({}));
      throw new Error(data.error || "Could not log in.");
    }
    location.reload();
  } catch (err) {
    status.textContent = "❌ " + err.message;
    btn.disabled = false;
  }
}

let accountEmail = null;

function showEmailCard() {
  document.getElementById("emailTitle").textContent = accountEmail
    ? "Your Email"
    : "Add Your Email";
  document.getElementById("emailInput").value = accountEmail || "";
  document.getElementById("emailPassword").value = "";
  document.getElementById("emailStatus").textContent = "";
  document.getElementById("emailCard").hidden = false;
  window.scrollTo({ top: 0 });
}

async function saveEmail(event) {
  event.preventDefault();
  const btn = document.getElementById("emailSaveBtn");
  const status = document.getElementById("emailStatus");
  const email = document.getElementById("emailInput").value.trim();

  btn.disabled = true;
  status.textContent = "";

  try {
    const response = await apiFetch("/api/auth/email", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        email,
        password: document.getElementById("emailPassword").value,
      }),
    });
    if (!response.ok) {
      const data = await response.json().catch(() => ({}));
      throw new Error(data.error || "Could not save the email.");
    }
    accountEmail = email;
    document.getElementById("emailCard").hidden = true;
    setStatus("✅ Your email is saved.", false);
  } catch (err) {
    status.textContent = "❌ " + err.message;
  } finally {
    btn.disabled = false;
  }
}

async function logout() {
  try {
    const response = await fetch("/api/auth/logout", { method: "POST" });
    if (!response.ok) throw new Error("Could not log out.");
    location.reload();
  } catch (err) {
    setStatus("❌ " + err.message, true);
  }
}

async function start() {
  try {
    const response = await fetch("/api/auth/me");
    if (!response.ok) throw new Error("Could not reach the server.");
    const data = await response.json();
    registrationCodeRequired = data.registrationCodeRequired;
    registrationClosed = data.registrationClosed;

    if (!data.username) {
      showAuth();
      return;
    }

    document.getElementById("accountName").textContent = data.username;
    document.getElementById("account").hidden = false;
    document.getElementById("appLayout").hidden = false;
    if (history.state?.chat) history.replaceState(null, "");
    fitChatInput();
    accountEmail = data.email;
    if (!accountEmail && !localStorage.getItem("email-later")) showEmailCard();
    loadTrips();
  } catch (err) {
    showAuth();
    document.getElementById("authStatus").textContent = "❌ " + err.message;
  }
}

document.getElementById("themeBtn").addEventListener("click", () => {
  const isLight = document.documentElement.dataset.theme === "light";
  localStorage.setItem("theme", isLight ? "dark" : "light");
  applyTheme();
});
matchMedia("(prefers-color-scheme: light)").addEventListener(
  "change",
  applyTheme,
);

document.getElementById("authForm").addEventListener("submit", submitAuth);
document.getElementById("emailForm").addEventListener("submit", saveEmail);
document
  .getElementById("accountName")
  .addEventListener("click", showEmailCard);
document.getElementById("emailCancelBtn").addEventListener("click", () => {
  localStorage.setItem("email-later", "1");
  document.getElementById("emailCard").hidden = true;
});
document.getElementById("newTripBtn").addEventListener("click", () => {
  startNewTrip();
  openChat();
});
document.getElementById("logoutBtn").addEventListener("click", logout);
document
  .getElementById("authToggleBtn")
  .addEventListener("click", () => setAuthMode(!isRegisterMode));

start();
