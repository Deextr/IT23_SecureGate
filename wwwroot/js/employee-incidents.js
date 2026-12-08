(() => {
    const root = document.querySelector("[data-employee-incidents]");
    if (!root) return;

    const modal = document.getElementById("sg-incident-report-modal");
    const form = document.getElementById("sg-incident-report-form");
    const errorBox = document.getElementById("sg-incident-report-error");
    const liveBanner = document.getElementById("sg-incident-live-banner");
    const submitBtn = document.getElementById("sg-incident-report-submit");
    const categorySelect = document.getElementById("ReportCategory");
    const eventSelect = document.getElementById("ReportRelatedAuditEventId");
    const timeInput = document.getElementById("ReportActivityOccurredAtLocal");
    const descInput = document.getElementById("ReportDescription");
    const tbody = document.getElementById("sg-incidents-tbody");
    const footer = document.getElementById("sg-incidents-footer");
    const rangeEl = document.getElementById("sg-incidents-range");

    let submitting = false;

    const showModalError = (message) => {
        if (!errorBox) return;
        errorBox.textContent = message || "";
        errorBox.hidden = !message;
    };

    const openModal = () => {
        if (!modal || typeof modal.showModal !== "function") return;
        showModalError("");
        modal.showModal();
        categorySelect?.focus();
    };

    const closeModal = () => {
        if (!modal) return;
        modal.close?.();
        modal.removeAttribute("open");
    };

    if (root.hasAttribute("data-open-report-modal")) {
        openModal();
        const url = new URL(window.location.href);
        if (url.searchParams.has("report") || url.searchParams.has("eventId")) {
            url.searchParams.delete("report");
            url.searchParams.delete("eventId");
            window.history.replaceState(null, "", url);
        }
    }

    root.querySelectorAll("[data-incident-report-open]").forEach((btn) => {
        btn.addEventListener("click", openModal);
    });

    document.querySelectorAll("[data-incident-report-close]").forEach((btn) => {
        btn.addEventListener("click", (event) => {
            event.preventDefault();
            closeModal();
        });
    });

    modal?.addEventListener("cancel", (event) => {
        event.preventDefault();
        closeModal();
    });

    modal?.addEventListener("click", (event) => {
        if (event.target === modal) closeModal();
    });

    eventSelect?.addEventListener("change", () => {
        const selected = eventSelect.options[eventSelect.selectedIndex];
        const occurred = selected?.getAttribute("data-occurred-local") || "";
        if (occurred && timeInput) {
            timeInput.value = occurred;
        }
    });

    const escapeHtml = (value) => String(value ?? "")
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;");

    const prependIncidentRow = (inc) => {
        if (!tbody || !inc) return;
        tbody.querySelector("[data-incidents-empty-row]")?.remove();

        const ipMeta = inc.relatedIp
            ? `<span class="sg-accounts-email">IP: ${escapeHtml(inc.relatedIp)}</span>`
            : "";
        const tr = document.createElement("tr");
        tr.innerHTML = `
            <td><code>${escapeHtml(inc.incidentCode)}</code></td>
            <td>
                <span class="sg-accounts-name">${escapeHtml(inc.categoryLabel)}</span>
                ${ipMeta}
            </td>
            <td class="sg-accounts-date">${escapeHtml(inc.createdAt)}</td>
            <td><span class="sg-badge ${escapeHtml(inc.statusBadge)}">${escapeHtml(inc.statusLabel)}</span></td>
            <td>${escapeHtml(inc.responsibleRole)}</td>
            <td>${escapeHtml(inc.latestUpdate)}</td>
            <td><a class="sg-btn-secondary sg-btn--compact" href="${escapeHtml(inc.detailsUrl)}">View Details</a></td>
        `;
        tbody.prepend(tr);

        const rowCount = tbody.querySelectorAll("tr").length;
        if (footer) footer.hidden = false;
        if (rangeEl) rangeEl.textContent = `Showing 1–${rowCount} of ${rowCount} results`;
    };

    form?.addEventListener("submit", async (event) => {
        event.preventDefault();
        if (submitting) return;

        const desc = (descInput?.value || "").trim();
        if (!categorySelect?.value) {
            showModalError("Select an incident category.");
            categorySelect?.focus();
            return;
        }
        if (desc.length < 10) {
            showModalError("Provide a description of at least 10 characters explaining the suspicious activity.");
            descInput?.focus();
            return;
        }

        submitting = true;
        showModalError("");
        const originalText = submitBtn?.textContent || "Submit Report";
        if (submitBtn) {
            submitBtn.disabled = true;
            submitBtn.textContent = "Submitting…";
        }

        try {
            const response = await fetch(form.action, {
                method: "POST",
                headers: { "X-Requested-With": "fetch" },
                body: new FormData(form)
            });

            const payload = await response.json().catch(() => null);
            if (!response.ok || !payload?.ok) {
                showModalError(payload?.message || "Could not submit your incident report. Check the details and try again.");
                return;
            }

            prependIncidentRow(payload.incident);
            form.reset();
            closeModal();

            if (liveBanner) {
                liveBanner.textContent = payload.message;
                liveBanner.hidden = false;
            }
        } catch {
            showModalError("A network error occurred while submitting the report. Please try again.");
        } finally {
            submitting = false;
            if (submitBtn) {
                submitBtn.disabled = false;
                submitBtn.textContent = originalText;
            }
        }
    });
})();

