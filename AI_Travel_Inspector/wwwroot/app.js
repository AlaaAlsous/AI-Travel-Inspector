const documents = [];
let currentPlan = null;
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

  btn.disabled = documents.length === 0;
}

async function buildPlan() {
  const btn = document.getElementById("planBtn");

  btn.disabled = true;
  setStatus("✨ Asking the AI to summarize your trip...", false);

  try {
    const response = await apiFetch("/api/travel", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ documents }),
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

    currentPlan = data;
    renderPlan(data);
    documents.length = 0;
    renderDocuments();
    setStatus("✅ Your trip is ready!", false);
    loadTrips();
    document.getElementById("planCard").scrollIntoView({ behavior: "smooth" });
  } catch (err) {
    setStatus("❌ " + err.message, true);
  } finally {
    btn.disabled = false;
  }
}

function renderPlan(plan) {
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

  document.getElementById("planSummary").textContent = plan.summary || "";

  const segments = document.getElementById("segmentsList");
  segments.innerHTML = "";
  (plan.segments || []).forEach(renderSegment);

  document.getElementById("deletePlanBtn").onclick = () =>
    deleteTrip(plan.id, plan.title);

  document.getElementById("editCard").hidden = true;

  const chatCard = document.getElementById("chatCard");
  chatCard.hidden = false;
  const chatMessages = document.getElementById("chatMessages");
  chatMessages.innerHTML = "";
  (plan.chatHistory || []).forEach((m) => appendChat(m.role, m.content));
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
chatForm.addEventListener("submit", sendChat);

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
    const response = await apiFetch(`/api/travel/${currentPlan.id}`, {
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

    currentPlan = data;
    document.getElementById("editCard").hidden = true;
    renderPlan(data);
    loadTrips();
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
  if (!currentPlan) return;

  const input = document.getElementById("chatInput");
  const sendBtn = document.getElementById("chatSendBtn");
  const message = input.value.trim();

  if (!message) return;

  appendChat("user", message);
  input.value = "";
  input.disabled = true;
  sendBtn.disabled = true;

  try {
    const response = await apiFetch(`/api/travel/${currentPlan.id}/chat`, {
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

    appendChat("assistant", data.answer);
    currentPlan.chatHistory = data.history;
  } catch (err) {
    appendChat("assistant", "❌ " + err.message);
  } finally {
    input.disabled = false;
    sendBtn.disabled = false;
    input.focus();
  }
}

function appendChat(role, content) {
  const container = document.getElementById("chatMessages");

  const msg = document.createElement("div");
  msg.className = `chat-msg ${role === "user" ? "user" : "assistant"}`;

  const bubble = document.createElement("div");
  bubble.className = "chat-bubble";
  bubble.textContent = content;

  msg.appendChild(bubble);
  container.appendChild(msg);
  container.scrollTop = container.scrollHeight;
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
      emoji.textContent = "✈️";

      const wrap = document.createElement("div");
      wrap.className = "trip-title-wrap";

      const title = document.createElement("div");
      title.className = "trip-title";
      title.textContent = trip.title || "Trip";

      const meta = document.createElement("div");
      meta.className = "trip-facts";
      meta.textContent = trip.destination || "";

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

  document.getElementById("planCard").hidden = true;
  document.getElementById("editCard").hidden = true;
  document.getElementById("chatCard").hidden = true;
  currentPlan = null;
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
  document.getElementById("appLayout").hidden = true;
  document.getElementById("account").hidden = true;
  document.getElementById("authCard").hidden = false;
}

function setAuthMode(registerMode) {
  isRegisterMode = registerMode;
  const label = registerMode ? "Create Account" : "Log In";
  const passwordInput = document.getElementById("authPassword");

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
document.getElementById("logoutBtn").addEventListener("click", logout);
document
  .getElementById("authToggleBtn")
  .addEventListener("click", () => setAuthMode(!isRegisterMode));

start();
