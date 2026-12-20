(() => {
  const state = {
    year: new Date().getFullYear(),
    month: new Date().getMonth() + 1,
    basis: "category",
    summary: null,
    categories: [],
    methods: ["Cash", "Upi", "CreditCard", "DebitCard", "BankTransfer", "Other"],
    statuses: ["Recorded", "Paid", "Pending", "Failed", "Cancelled", "Unknown"],
    expenses: [],
    smsDrafts: [],
    csvAnalyzed: null,
    toastTimer: null
  };

  const $ = (id) => document.getElementById(id);

  function esc(str) {
    return String(str ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function showToast(msg, kind = "ok") {
    const el = $("toast");
    el.textContent = msg;
    el.className = `toast ${kind}`;
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(() => el.classList.add("hidden"), 3200);
  }

  function toDatetimeLocal(value) {
    const d = value ? new Date(value) : new Date();
    const pad = (n) => String(n).padStart(2, "0");
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
  }

  async function api(url, opts = {}) {
    const headers = Object.assign({}, opts.headers || {});
    if (opts.json !== undefined) {
      headers["Content-Type"] = "application/json";
      opts.body = JSON.stringify(opts.json);
      delete opts.json;
    }
    const res = await fetch(url, Object.assign({ credentials: "same-origin" }, opts, { headers }));
    if (res.status === 401 && !url.startsWith("/api/auth/")) {
      showLogin();
      throw new Error("Session expired. Enter PIN again.");
    }
    const contentType = res.headers.get("Content-Type") || "";
    const data = contentType.includes("application/json") ? await res.json() : await res.text();
    if (!res.ok) {
      throw new Error((data && data.error) || `Request failed (${res.status})`);
    }
    return data;
  }

  function showLogin(msg = "") {
    $("app-shell").classList.add("hidden");
    $("login-screen").classList.remove("hidden");
    const err = $("login-error");
    if (msg) {
      err.textContent = msg;
      err.classList.remove("hidden");
    } else {
      err.classList.add("hidden");
    }
    $("pin-input").focus();
  }

  async function showApp() {
    $("login-screen").classList.add("hidden");
    $("app-shell").classList.remove("hidden");
    await loadAll();
  }

  function switchTab(name) {
    document.querySelectorAll(".nav-item").forEach((b) => b.classList.toggle("active", b.dataset.tab === name));
    document.querySelectorAll(".tab-panel").forEach((p) => p.classList.toggle("active", p.id === `tab-${name}`));
    if (name === "expenses") loadExpenses();
    if (name === "sms") loadSms();
    if (name === "categories") loadCategories();
    if (name === "dashboard") loadDashboard();
  }

  async function loadAll() {
    await loadStats();
    await loadCategories();
    await Promise.all([loadDashboard(), loadSms(), loadExpenses()]);
  }

  async function loadStats() {
    const s = await api("/api/settings/stats");
    if (Array.isArray(s.paymentMethods) && s.paymentMethods.length) state.methods = s.paymentMethods;
    if (Array.isArray(s.statuses) && s.statuses.length) state.statuses = s.statuses;
    $("sidebar-stats").textContent = `${s.totalExpensesCount} expenses • ${s.formattedLifetimeSpend} • v${s.displayVersion}`;
    updateSmsBadge(s.pendingSmsCount);
    populateEnumSelects();
  }

  function populateEnumSelects() {
    const fill = (id, items, includeAll) => {
      const sel = $(id);
      if (!sel) return;
      const cur = sel.value;
      sel.innerHTML = (includeAll ? `<option value="">All</option>` : "") +
        items.map((x) => `<option value="${esc(x)}">${esc(x)}</option>`).join("");
      if (cur) sel.value = cur;
    };
    fill("exp-filter-method", state.methods, true);
    fill("exp-filter-status", state.statuses, true);
    fill("ef-method", state.methods, false);
    fill("ef-status", state.statuses, false);
    fill("sf-method", state.methods, false);
  }

  function updateSmsBadge(count) {
    const badge = $("sms-nav-badge");
    if (count > 0) {
      badge.textContent = count > 99 ? "99+" : String(count);
      badge.classList.remove("hidden");
    } else {
      badge.classList.add("hidden");
    }
  }

  async function loadDashboard() {
    const [summary, recents] = await Promise.all([
      api(`/api/summary?year=${state.year}&month=${state.month}`),
      api(`/api/expenses?limit=6`)
    ]);
    state.summary = summary;
    $("dash-month-label").textContent = summary.monthName || `${state.year}-${state.month}`;
    $("dash-month-subtitle").textContent = `Spending in ${summary.monthName}`;
    $("dash-total").textContent = summary.formattedTotalAmount;
    $("dash-count").textContent = summary.transactionCount;
    $("dash-avg").textContent = summary.formattedAverageAmount;
    renderChart();

    const container = $("dash-recent");
    if (!recents.length) {
      container.innerHTML = `<div class="empty">No expenses yet. Click "+ Add Expense" to start.</div>`;
      return;
    }
    container.innerHTML = recents.map((e) => `
      <div class="list-row">
        <div>
          <strong>${esc(e.displayTitle)}</strong>
          <div class="list-meta">${esc(e.category)} • ${esc(e.paymentMethod)} • ${esc(e.formattedDate)}</div>
        </div>
        <div class="right">
          <strong>${esc(e.formattedAmount)}</strong>
          <div class="list-meta" style="color:${esc(e.statusColor)}">${esc(e.statusText)}</div>
        </div>
      </div>`).join("");
  }

  function renderChart() {
    const s = state.summary;
    if (!s) return;
    const items = state.basis === "category" ? s.categoryTotals : s.paymentMethodTotals;
    const box = $("donut-chart");
    const legend = $("chart-legend");

    if (!items || !items.length || s.totalAmount <= 0) {
      box.innerHTML = `<svg viewBox="0 0 42 42" width="200" height="200"><circle cx="21" cy="21" r="15.915" fill="transparent" stroke="#25293A" stroke-width="5"/><text x="21" y="22.5" text-anchor="middle" fill="#8E8E93" font-size="4.5">No Data</text></svg>`;
      legend.innerHTML = `<div class="muted tiny">No Paid/Recorded expenses in this month.</div>`;
      return;
    }

    let offset = 25;
    const circles = items.map((it) => {
      const pct = Math.max(0, Math.min(100, it.percentage));
      const c = `<circle cx="21" cy="21" r="15.915" fill="transparent" stroke="${esc(it.colorHex)}" stroke-width="5.2" stroke-dasharray="${pct} ${100 - pct}" stroke-dashoffset="${offset}"></circle>`;
      offset -= pct;
      return c;
    }).join("");

    box.innerHTML = `<svg viewBox="0 0 42 42" width="200" height="200">
      <circle cx="21" cy="21" r="15.915" fill="transparent" stroke="#1C1F2D" stroke-width="5.2"/>
      ${circles}
      <text x="21" y="20.5" text-anchor="middle" fill="#FFFFFF" font-size="4.3" font-weight="700">${esc(s.formattedTotalAmount)}</text>
      <text x="21" y="25" text-anchor="middle" fill="#8E8E93" font-size="2.6">${s.transactionCount} txns</text>
    </svg>`;

    legend.innerHTML = items.map((it) => {
      const label = state.basis === "category" ? it.categoryName : it.name;
      return `<div class="legend-row">
        <div class="legend-top">
          <span>${esc(it.icon)} ${esc(label)} <span class="muted tiny">(${it.count})</span></span>
          <span><strong>${esc(it.formattedAmount)}</strong> <span class="muted tiny">${esc(it.formattedPercentage)}</span></span>
        </div>
        <div class="progress"><span style="width:${Math.min(100, it.percentage)}%;background:${esc(it.colorHex)}"></span></div>
      </div>`;
    }).join("");
  }

  async function loadExpenses() {
    const params = new URLSearchParams();
    const q = $("exp-search").value.trim();
    const cat = $("exp-filter-cat").value;
    const method = $("exp-filter-method").value;
    const status = $("exp-filter-status").value;
    const monthVal = $("exp-filter-month").value;
    if (q) params.set("q", q);
    if (cat) params.set("category", cat);
    if (method) params.set("method", method);
    if (status) params.set("status", status);
    if (monthVal && monthVal.includes("-")) {
      const [y, m] = monthVal.split("-");
      params.set("year", y);
      params.set("month", String(Number(m)));
    }
    const list = await api(`/api/expenses?${params.toString()}`);
    state.expenses = list;
    $("exp-count-label").textContent = `${list.length} expense(s)`;

    const tbody = $("exp-table-body");
    const empty = $("exp-empty");
    if (!list.length) {
      tbody.innerHTML = "";
      empty.classList.remove("hidden");
      return;
    }
    empty.classList.add("hidden");
    tbody.innerHTML = list.map((e) => `
      <tr>
        <td>${esc(e.formattedDate)}</td>
        <td>
          <strong>${esc(e.displayTitle)}</strong>
          ${e.note ? `<div class="note-line">${esc(e.note)}</div>` : ""}
        </td>
        <td>${esc(e.category)}</td>
        <td>${esc(e.paymentMethod)}</td>
        <td><span class="status-pill" style="color:${esc(e.statusColor)}">${esc(e.statusText)}</span></td>
        <td class="right"><strong>${esc(e.formattedAmount)}</strong></td>
        <td class="right">
          <div class="row-actions">
            <button class="btn btn-secondary btn-sm" data-edit="${esc(e.id)}">Edit</button>
            <button class="btn btn-danger btn-sm" data-del="${esc(e.id)}">Delete</button>
          </div>
        </td>
      </tr>`).join("");
  }

  function openExpenseModal(expense = null) {
    $("expense-modal-title").textContent = expense ? "Edit Expense" : "Add Expense";
    $("ef-id").value = expense ? expense.id : "";
    $("ef-amount").value = expense ? expense.amount : "";
    $("ef-date").value = toDatetimeLocal(expense ? expense.expenseDate : null);
    $("ef-merchant").value = expense ? (expense.merchantName || "") : "";
    $("ef-category").value = expense ? expense.category : (state.categories[0]?.name || "Other");
    $("ef-method").value = expense ? expense.paymentMethod : "Upi";
    $("ef-status").value = expense ? expense.status : "Recorded";
    $("ef-upi").value = expense ? (expense.upiId || "") : "";
    $("ef-ref").value = expense ? (expense.paymentReference || "") : "";
    $("ef-note").value = expense ? (expense.note || "") : "";
    $("expense-modal").classList.remove("hidden");
  }

  async function saveExpense(ev) {
    ev.preventDefault();
    const id = $("ef-id").value;
    const payload = {
      amount: Number($("ef-amount").value),
      merchantName: $("ef-merchant").value.trim() || null,
      category: $("ef-category").value || "Other",
      paymentMethod: $("ef-method").value || "Cash",
      status: $("ef-status").value || "Recorded",
      expenseDate: $("ef-date").value || new Date().toISOString(),
      upiId: $("ef-upi").value.trim() || null,
      paymentReference: $("ef-ref").value.trim() || null,
      note: $("ef-note").value.trim() || null
    };
    if (id) {
      await api(`/api/expenses/${id}`, { method: "PUT", json: payload });
      showToast("Expense updated.");
    } else {
      await api("/api/expenses", { method: "POST", json: payload });
      showToast("Expense added.");
    }
    $("expense-modal").classList.add("hidden");
    await Promise.all([loadExpenses(), loadDashboard(), loadStats()]);
  }

  async function deleteExpense(id) {
    if (!confirm("Delete this expense permanently?")) return;
    await api(`/api/expenses/${id}`, { method: "DELETE" });
    showToast("Expense deleted.");
    await Promise.all([loadExpenses(), loadDashboard(), loadStats()]);
  }

  async function loadCategories() {
    const list = await api("/api/categories");
    state.categories = list;

    const fillCats = (id, includeAll) => {
      const sel = $(id);
      if (!sel) return;
      const cur = sel.value;
      sel.innerHTML = (includeAll ? `<option value="">All Categories</option>` : "") +
        list.map((c) => `<option value="${esc(c.name)}">${esc(c.name)}</option>`).join("");
      if (cur) sel.value = cur;
    };
    fillCats("exp-filter-cat", true);
    fillCats("ef-category", false);
    fillCats("sf-category", false);

    $("cat-grid").innerHTML = list.map((c) => `
      <div class="cat-card">
        <div class="cat-icon" style="background:${esc(c.colorHex)}26;color:${esc(c.colorHex)}">${esc(c.icon)}</div>
        <div>
          <strong>${esc(c.name)}</strong>
          <div class="tiny muted">${c.isDefault ? "Default" : "Custom"}</div>
        </div>
      </div>`).join("");
  }

  async function loadSms() {
    const res = await api("/api/sms/pending");
    state.smsDrafts = res.drafts || [];
    updateSmsBadge(res.pendingCount);
    $("sms-subtitle").textContent = `${res.pendingCount} pending review • ${res.dismissedCount} dismissed`;
    const restoreBtn = $("sms-restore-btn");
    if (res.dismissedCount > 0) {
      restoreBtn.textContent = `Show Dismissed (${res.dismissedCount})`;
      restoreBtn.classList.remove("hidden");
    } else {
      restoreBtn.classList.add("hidden");
    }

    const list = $("sms-list");
    const empty = $("sms-empty");
    if (!state.smsDrafts.length) {
      list.innerHTML = "";
      empty.classList.remove("hidden");
      return;
    }
    empty.classList.add("hidden");
    list.innerHTML = state.smsDrafts.map((d) => `
      <div class="sms-card">
        <div class="sms-top">
          <div>
            <strong>${esc(d.displayTitle)}</strong>
            <div class="list-meta">${esc(d.sender)} • ${esc(d.formattedDateTime)}</div>
          </div>
          <div class="sms-amount">${esc(d.formattedAmount)}</div>
        </div>
        <div class="list-meta">${esc(d.category)} • ${esc(d.paymentMethod)}</div>
        <div class="raw-sms">${esc(d.rawMessage)}</div>
        <div class="sms-actions">
          <button class="btn btn-danger btn-sm" data-sms-dismiss="${esc(d.id)}">Dismiss</button>
          <button class="btn btn-secondary btn-sm" data-sms-edit="${esc(d.id)}">Edit</button>
          <button class="btn btn-success btn-sm" data-sms-approve="${esc(d.id)}">Approve</button>
        </div>
      </div>`).join("");
  }

  function openSmsModal(draft) {
    $("sf-id").value = draft.id;
    $("sf-raw").textContent = draft.rawMessage;
    $("sf-amount").value = draft.amount;
    $("sf-date").value = toDatetimeLocal(draft.transactionDate);
    $("sf-merchant").value = draft.merchantName || "";
    $("sf-category").value = draft.category || "Other";
    $("sf-method").value = draft.paymentMethod || "Upi";
    $("sf-note").value = draft.note || "";
    $("sms-modal").classList.remove("hidden");
  }

  function wireEvents() {
    $("login-form").addEventListener("submit", async (e) => {
      e.preventDefault();
      try {
        await api("/api/auth/login", { method: "POST", json: { pin: $("pin-input").value.trim() } });
        $("pin-input").value = "";
        await showApp();
      } catch (err) {
        showLogin(err.message);
      }
    });

    $("logout-btn").addEventListener("click", async () => {
      await api("/api/auth/logout", { method: "POST" }).catch(() => {});
      showLogin();
    });

    document.querySelectorAll(".nav-item").forEach((b) =>
      b.addEventListener("click", () => switchTab(b.dataset.tab)));

    document.querySelectorAll("[data-goto]").forEach((b) =>
      b.addEventListener("click", () => switchTab(b.dataset.goto)));

    document.querySelectorAll(".seg").forEach((b) =>
      b.addEventListener("click", () => {
        document.querySelectorAll(".seg").forEach((x) => x.classList.remove("active"));
        b.classList.add("active");
        state.basis = b.dataset.basis;
        renderChart();
      }));

    $("dash-prev-month").addEventListener("click", () => {
      state.month--;
      if (state.month < 1) { state.month = 12; state.year--; }
      loadDashboard();
    });
    $("dash-next-month").addEventListener("click", () => {
      state.month++;
      if (state.month > 12) { state.month = 1; state.year++; }
      loadDashboard();
    });

    $("dash-add-btn").addEventListener("click", () => openExpenseModal(null));
    $("exp-add-btn").addEventListener("click", () => openExpenseModal(null));
    $("expense-form").addEventListener("submit", (e) => saveExpense(e).catch((err) => showToast(err.message, "err")));

    ["exp-search", "exp-filter-cat", "exp-filter-method", "exp-filter-status", "exp-filter-month"].forEach((id) => {
      $(id).addEventListener(id === "exp-search" ? "input" : "change", () => loadExpenses().catch(() => {}));
    });
    $("exp-clear-filters").addEventListener("click", () => {
      ["exp-search", "exp-filter-cat", "exp-filter-method", "exp-filter-status", "exp-filter-month"].forEach((id) => $(id).value = "");
      loadExpenses();
    });

    $("exp-table-body").addEventListener("click", (e) => {
      const editId = e.target.dataset.edit;
      const delId = e.target.dataset.del;
      if (editId) {
        const exp = state.expenses.find((x) => x.id === editId);
        if (exp) openExpenseModal(exp);
      } else if (delId) {
        deleteExpense(delId).catch((err) => showToast(err.message, "err"));
      }
    });

    $("export-csv-btn").addEventListener("click", () => {
      const monthVal = $("exp-filter-month").value;
      const qs = monthVal && monthVal.includes("-")
        ? `?year=${monthVal.split("-")[0]}&month=${Number(monthVal.split("-")[1])}`
        : "";
      window.location.href = `/api/export/csv${qs}`;
    });

    $("category-form").addEventListener("submit", async (e) => {
      e.preventDefault();
      try {
        await api("/api/categories", {
          method: "POST",
          json: {
            name: $("cat-name").value.trim(),
            icon: $("cat-icon").value.trim() || "📁",
            colorHex: $("cat-color").value || "#0A84FF"
          }
        });
        $("cat-name").value = "";
        showToast("Category added.");
        await loadCategories();
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    $("sms-scan-btn").addEventListener("click", async () => {
      try {
        const res = await api("/api/sms/scan?days=30", { method: "POST" });
        showToast(res.permissionGranted
          ? `Scanned ${res.totalMessagesScanned} SMS — ${res.newDraftsAdded} new.`
          : "Grant SMS permission on your phone first.");
        await Promise.all([loadSms(), loadStats()]);
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    $("sms-restore-btn").addEventListener("click", async () => {
      try {
        const res = await api("/api/sms/restore-dismissed", { method: "POST" });
        showToast(`Restored ${res.restoredCount} dismissed alert(s).`);
        await Promise.all([loadSms(), loadStats()]);
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    $("sms-list").addEventListener("click", async (e) => {
      const approveId = e.target.dataset.smsApprove;
      const dismissId = e.target.dataset.smsDismiss;
      const editId = e.target.dataset.smsEdit;
      try {
        if (approveId) {
          await api(`/api/sms/${approveId}/approve`, { method: "POST", json: {} });
          showToast("Approved & added to ledger.");
          await Promise.all([loadSms(), loadDashboard(), loadStats()]);
        } else if (dismissId) {
          await api(`/api/sms/${dismissId}/dismiss`, { method: "POST" });
          showToast("SMS dismissed.");
          await Promise.all([loadSms(), loadStats()]);
        } else if (editId) {
          const draft = state.smsDrafts.find((d) => d.id === editId);
          if (draft) openSmsModal(draft);
        }
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    $("sms-form").addEventListener("submit", async (e) => {
      e.preventDefault();
      try {
        const id = $("sf-id").value;
        await api(`/api/sms/${id}/approve`, {
          method: "POST",
          json: {
            amount: Number($("sf-amount").value),
            merchantName: $("sf-merchant").value.trim(),
            category: $("sf-category").value,
            paymentMethod: $("sf-method").value,
            transactionDate: $("sf-date").value,
            note: $("sf-note").value.trim()
          }
        });
        $("sms-modal").classList.add("hidden");
        showToast("SMS approved & saved to ledger.");
        await Promise.all([loadSms(), loadDashboard(), loadStats()]);
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    $("csv-analyze-btn").addEventListener("click", async () => {
      const file = $("csv-file-input").files[0];
      if (!file) { showToast("Select a CSV file first.", "err"); return; }
      try {
        const text = await file.text();
        const res = await api(`/api/csv/analyze?fileName=${encodeURIComponent(file.name)}`, {
          method: "POST",
          headers: { "Content-Type": "text/csv; charset=utf-8" },
          body: text
        });
        state.csvAnalyzed = res;
        $("csv-count").textContent = res.totalExpensesCount;
        $("csv-total").textContent = res.formattedTotalAmount;
        $("csv-avg").textContent = res.formattedAverageAmount;
        $("csv-title").textContent = `${res.statementTitle} (${res.fileName})`;
        $("csv-rows").innerHTML = (res.expenses || []).slice(0, 25).map((e) => `
          <div class="list-row">
            <div>
              <strong>${esc(e.merchantName || e.category)}</strong>
              <div class="list-meta">${esc(e.category)} • ${esc(e.paymentMethod)}</div>
            </div>
            <strong>₹${Number(e.amount).toLocaleString("en-IN")}</strong>
          </div>`).join("");
        $("csv-preview").classList.remove("hidden");
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    $("csv-import-btn").addEventListener("click", async () => {
      if (!state.csvAnalyzed?.expenses?.length) return;
      try {
        const res = await api("/api/csv/import", {
          method: "POST",
          json: { expenses: state.csvAnalyzed.expenses }
        });
        showToast(`Imported ${res.inserted} expense(s), skipped ${res.skipped} duplicate(s).`);
        $("csv-preview").classList.add("hidden");
        await Promise.all([loadDashboard(), loadExpenses(), loadStats()]);
      } catch (err) {
        showToast(err.message, "err");
      }
    });

    document.querySelectorAll("[data-close]").forEach((el) =>
      el.addEventListener("click", () => $(el.dataset.close).classList.add("hidden")));
  }

  async function init() {
    wireEvents();
    try {
      const status = await api("/api/auth/status");
      if (status.authenticated) {
        await showApp();
      } else {
        showLogin();
      }
    } catch {
      showLogin();
    }
  }

  init();
})();
