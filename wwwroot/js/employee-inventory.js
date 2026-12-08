(() => {
    "use strict";

    const openDialog = (dialog) => {
        if (!dialog || typeof dialog.showModal !== "function" || dialog.open) return;
        dialog.showModal();
    };

    const closeDialog = (dialog) => {
        if (!dialog) return;
        dialog.close?.();
        dialog.removeAttribute("open");
    };

    const escapeHtml = (value) => String(value ?? "")
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;");

    document.querySelectorAll("[data-inv-modal-close]").forEach((btn) => {
        btn.addEventListener("click", (event) => {
            event.preventDefault();
            const id = btn.getAttribute("data-inv-modal-close");
            closeDialog(id ? document.getElementById(id) : btn.closest("dialog"));
        });
    });

    document.querySelectorAll("dialog.sg-modal").forEach((dialog) => {
        if (!dialog.id || !dialog.id.startsWith("sg-inv-")) return;
        dialog.addEventListener("cancel", (event) => {
            event.preventDefault();
            closeDialog(dialog);
        });
        dialog.addEventListener("click", (event) => {
            if (event.target === dialog) closeDialog(dialog);
        });
    });

    // Dynamic "+ Add new category..." toggle
    const syncCategoryToggle = (select) => {
        const targetId = select.getAttribute("data-inv-category-select");
        const wrap = targetId ? document.getElementById(targetId) : null;
        if (!wrap) return;
        const input = wrap.querySelector("input");
        const isNew = select.value === "__new__";
        wrap.hidden = !isNew;
        if (input) {
            input.required = isNew;
            if (!isNew) input.value = "";
        }
    };

    document.querySelectorAll("[data-inv-category-select]").forEach((select) => {
        syncCategoryToggle(select);
        select.addEventListener("change", () => syncCategoryToggle(select));
    });

    const restoreSubmitButton = (form) => {
        const btn = form.querySelector("[data-submit]");
        if (!btn) return;
        btn.disabled = false;
        if (btn.dataset.label) btn.textContent = btn.dataset.label;
    };

    // Double-submit protection for standard inventory POST forms
    document.querySelectorAll("form[data-inv-prevent-double-submit]").forEach((form) => {
        form.addEventListener("submit", (event) => {
            if (form.dataset.invSubmitting === "true") {
                event.preventDefault();
                return;
            }
            if (typeof form.checkValidity === "function" && !form.checkValidity()) {
                event.preventDefault();
                restoreSubmitButton(form);
                form.reportValidity?.();
                return;
            }
            form.dataset.invSubmitting = "true";
        });
    });

    // =========================================================================
    // 1. Consolidated Employee Dashboard — Dual-Series Stock Movement Line Graph
    // =========================================================================
    const dashRoot = document.querySelector("[data-inv-dashboard]");
    if (dashRoot) {
        const form = dashRoot.querySelector("[data-inv-chart-form]");
        const frame = dashRoot.querySelector("[data-inv-chart-frame]");
        const canvas = document.getElementById("sg-inv-movement-chart");
        const emptyBox = document.getElementById("sg-inv-chart-empty");
        const rangeLabelEl = dashRoot.querySelector("[data-inv-range-label]");
        const rangeErrorEl = dashRoot.querySelector("[data-inv-range-error]");
        const totalInEl = dashRoot.querySelector("[data-inv-total-in]");
        const totalOutEl = dashRoot.querySelector("[data-inv-total-out]");
        const axisNoteEl = dashRoot.querySelector("[data-inv-axis-note]");
        const txCountEl = dashRoot.querySelector("[data-inv-tx-count-note]");
        const customGroup = dashRoot.querySelector("[data-inv-custom]");

        let currentPayload = null;
        let chartState = { activeIndex: null, layout: null, tip: null };

        const chartPalette = () => {
            const root = document.documentElement;
            const styles = getComputedStyle(root);
            const isDark = root.getAttribute("data-theme") === "dark";
            return {
                isDark,
                axis: styles.getPropertyValue("--sg-line").trim() || "#d5dee8",
                text: styles.getPropertyValue("--sg-text-muted").trim() || "#7a8a9c",
                inStroke: isDark ? "#7eb0e3" : "#1a3550",
                inFillTop: isDark ? "rgba(126, 176, 227, 0.30)" : "rgba(26, 53, 80, 0.16)",
                inFillBottom: isDark ? "rgba(11, 25, 44, 0.0)" : "rgba(26, 53, 80, 0.01)",
                outStroke: isDark ? "#e0b07a" : "#9c5309",
                outFillTop: isDark ? "rgba(224, 176, 122, 0.22)" : "rgba(156, 83, 9, 0.11)",
                outFillBottom: isDark ? "rgba(11, 25, 44, 0.0)" : "rgba(156, 83, 9, 0.01)",
                pointRing: isDark ? "#121f30" : "#ffffff"
            };
        };

        const niceMax = (rawMax) => {
            const val = Math.max(1, Number(rawMax) || 1);
            if (val <= 4) return 4;
            const mag = Math.pow(10, Math.floor(Math.log10(val)));
            const norm = val / mag;
            const nice = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10;
            return Math.ceil(val / (nice * mag / 4)) * Math.max(1, (nice * mag) / 4);
        };

        const traceSmoothLine = (ctx, points, tension = 0.32) => {
            if (points.length === 0) return;
            ctx.moveTo(points[0].x, points[0].y);
            if (points.length === 1) return;
            for (let i = 0; i < points.length - 1; i++) {
                const p0 = points[Math.max(0, i - 1)];
                const p1 = points[i];
                const p2 = points[i + 1];
                const p3 = points[Math.min(points.length - 1, i + 2)];
                const cp1x = p1.x + (p2.x - p0.x) * tension;
                const cp1y = p1.y + (p2.y - p0.y) * tension;
                const cp2x = p2.x - (p3.x - p1.x) * tension;
                const cp2y = p2.y - (p3.y - p1.y) * tension;
                ctx.bezierCurveTo(cp1x, cp1y, cp2x, cp2y, p2.x, p2.y);
            }
        };

        const computeLayout = (payload, width, height) => {
            const labels = payload.labels || [];
            const tooltipLabels = payload.tooltipLabels || labels;
            const inVals = (payload.stockInValues || []).map((v) => Number(v) || 0);
            const outVals = (payload.stockOutValues || []).map((v) => Number(v) || 0);
            const pad = { l: 48, r: 18, t: 20, b: 36 };
            const w = Math.max(40, width - pad.l - pad.r);
            const h = Math.max(40, height - pad.t - pad.b);
            const baseline = pad.t + h;
            const rawMax = Math.max(1, ...inVals, ...outVals);
            const max = niceMax(rawMax);
            const count = labels.length;
            const denom = Math.max(1, count - 1);

            const xAt = (i) => pad.l + (count === 1 ? w / 2 : (i / denom) * w);
            const yAt = (v) => baseline - (Math.max(0, v) / max) * h;

            const inPoints = labels.map((_, i) => ({ x: xAt(i), y: yAt(inVals[i] ?? 0) }));
            const outPoints = labels.map((_, i) => ({ x: xAt(i), y: yAt(outVals[i] ?? 0) }));

            return {
                labels,
                tooltipLabels,
                inVals,
                outVals,
                inPoints,
                outPoints,
                max,
                pad,
                w,
                h,
                baseline,
                width,
                height
            };
        };

        const drawDualChart = (ctx, layout, colors, activeIndex) => {
            const { labels, inPoints, outPoints, max, pad, w, h, baseline, height } = layout;

            // Horizontal Y gridlines (0%, 25%, 50%, 75%, 100%)
            ctx.font = "11px Segoe UI, sans-serif";
            ctx.textAlign = "right";
            const ticks = 4;
            for (let t = 0; t <= ticks; t++) {
                const ratio = t / ticks;
                const y = baseline - ratio * h;
                const tickValue = Math.round(max * ratio);
                ctx.strokeStyle = colors.axis;
                ctx.lineWidth = 1;
                ctx.globalAlpha = t === 0 ? (colors.isDark ? 0.45 : 0.9) : (colors.isDark ? 0.16 : 0.45);
                ctx.beginPath();
                ctx.moveTo(pad.l, y);
                ctx.lineTo(pad.l + w, y);
                ctx.stroke();
                ctx.globalAlpha = 1;
                ctx.fillStyle = colors.text;
                ctx.fillText(tickValue.toLocaleString(), pad.l - 8, y + 4);
            }

            if (inPoints.length === 0) return;

            // Subtle vertical guide on hover/touch
            if (activeIndex !== null && activeIndex >= 0 && inPoints[activeIndex]) {
                const gx = inPoints[activeIndex].x;
                ctx.strokeStyle = colors.inStroke;
                ctx.lineWidth = 1.25;
                ctx.globalAlpha = colors.isDark ? 0.55 : 0.35;
                ctx.beginPath();
                ctx.moveTo(gx, pad.t);
                ctx.lineTo(gx, baseline);
                ctx.stroke();
                ctx.globalAlpha = 1;
            }

            // Area fill for Stock In
            if (inPoints.length > 1) {
                const fillIn = ctx.createLinearGradient(0, pad.t, 0, baseline);
                fillIn.addColorStop(0, colors.inFillTop);
                fillIn.addColorStop(1, colors.inFillBottom);
                ctx.beginPath();
                traceSmoothLine(ctx, inPoints);
                ctx.lineTo(inPoints[inPoints.length - 1].x, baseline);
                ctx.lineTo(inPoints[0].x, baseline);
                ctx.closePath();
                ctx.fillStyle = fillIn;
                ctx.fill();

                const fillOut = ctx.createLinearGradient(0, pad.t, 0, baseline);
                fillOut.addColorStop(0, colors.outFillTop);
                fillOut.addColorStop(1, colors.outFillBottom);
                ctx.beginPath();
                traceSmoothLine(ctx, outPoints);
                ctx.lineTo(outPoints[outPoints.length - 1].x, baseline);
                ctx.lineTo(outPoints[0].x, baseline);
                ctx.closePath();
                ctx.fillStyle = fillOut;
                ctx.fill();
            }

            // Stock Out line (dashed amber/bronze)
            ctx.save();
            ctx.lineCap = "round";
            ctx.lineJoin = "round";
            ctx.setLineDash([6, 4]);
            ctx.beginPath();
            traceSmoothLine(ctx, outPoints);
            ctx.strokeStyle = colors.outStroke;
            ctx.lineWidth = 2.4;
            ctx.stroke();
            ctx.restore();

            // Stock In line (solid navy)
            ctx.save();
            ctx.lineCap = "round";
            ctx.lineJoin = "round";
            ctx.beginPath();
            traceSmoothLine(ctx, inPoints);
            ctx.strokeStyle = colors.inStroke;
            ctx.lineWidth = 2.6;
            ctx.stroke();
            ctx.restore();

            // Point markers (Stock In circles, Stock Out diamonds)
            const sparseMarkers = labels.length <= 16;
            inPoints.forEach((p, i) => {
                const isActive = activeIndex === i;
                if (!sparseMarkers && !isActive && labels.length > 16 && i % Math.ceil(labels.length / 10) !== 0) return;

                const r = isActive ? 5.5 : 3.5;
                ctx.beginPath();
                ctx.arc(p.x, p.y, r + 1.5, 0, Math.PI * 2);
                ctx.fillStyle = colors.pointRing;
                ctx.fill();

                ctx.beginPath();
                ctx.arc(p.x, p.y, r, 0, Math.PI * 2);
                ctx.fillStyle = colors.inStroke;
                ctx.fill();
            });

            outPoints.forEach((p, i) => {
                const isActive = activeIndex === i;
                if (!sparseMarkers && !isActive && labels.length > 16 && i % Math.ceil(labels.length / 10) !== 0) return;

                const r = isActive ? 6 : 4;
                ctx.beginPath();
                ctx.moveTo(p.x, p.y - (r + 1.5));
                ctx.lineTo(p.x + (r + 1.5), p.y);
                ctx.lineTo(p.x, p.y + (r + 1.5));
                ctx.lineTo(p.x - (r + 1.5), p.y);
                ctx.closePath();
                ctx.fillStyle = colors.pointRing;
                ctx.fill();

                ctx.beginPath();
                ctx.moveTo(p.x, p.y - r);
                ctx.lineTo(p.x + r, p.y);
                ctx.lineTo(p.x, p.y + r);
                ctx.lineTo(p.x - r, p.y);
                ctx.closePath();
                ctx.fillStyle = colors.outStroke;
                ctx.fill();
            });

            // X-axis date labels
            ctx.fillStyle = colors.text;
            ctx.font = "11px Segoe UI, sans-serif";
            ctx.textAlign = "center";
            const maxTicks = w < 440 ? 4 : w < 700 ? 6 : 8;
            const step = Math.max(1, Math.ceil(labels.length / maxTicks));
            labels.forEach((label, i) => {
                if (labels.length > 1 && i % step !== 0 && i !== labels.length - 1) return;
                const x = Math.min(pad.l + w - 18, Math.max(pad.l + 18, inPoints[i].x));
                ctx.fillText(label, x, height - 10);
            });
        };

        const paintDashboardChart = () => {
            if (!canvas || !chartState.layout) return;
            const colors = chartPalette();
            const ratio = window.devicePixelRatio || 1;
            const { width, height } = chartState.layout;
            canvas.width = Math.floor(width * ratio);
            canvas.height = Math.floor(height * ratio);
            const ctx = canvas.getContext("2d");
            if (!ctx) return;
            ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
            ctx.clearRect(0, 0, width, height);
            drawDualChart(ctx, chartState.layout, colors, chartState.activeIndex);
        };

        const ensureChartTooltip = () => {
            if (!canvas || !frame || canvas.dataset.chartBound === "1") return;
            canvas.dataset.chartBound = "1";
            canvas.classList.add("sg-dash-chart-canvas");

            let tip = frame.querySelector(".sg-dash-chart-tooltip");
            if (!tip) {
                tip = document.createElement("div");
                tip.className = "sg-dash-chart-tooltip sg-inv-tooltip";
                tip.hidden = true;
                tip.setAttribute("role", "tooltip");
                frame.appendChild(tip);
            }
            chartState.tip = tip;

            const hideTip = () => {
                chartState.activeIndex = null;
                tip.hidden = true;
                paintDashboardChart();
            };

            const showTip = (index) => {
                const layout = chartState.layout;
                if (!layout || index < 0 || index >= layout.labels.length) {
                    hideTip();
                    return;
                }
                chartState.activeIndex = index;
                const pIn = layout.inPoints[index];
                const pOut = layout.outPoints[index];
                const label = layout.tooltipLabels[index] || layout.labels[index] || "";
                const inVal = layout.inVals[index] ?? 0;
                const outVal = layout.outVals[index] ?? 0;

                tip.innerHTML = `
                    <p class="sg-dash-chart-tooltip-label">${escapeHtml(label)}</p>
                    <div class="sg-inv-tooltip-row">
                        <span class="sg-inv-tooltip-series"><span class="sg-inv-tooltip-dot sg-inv-tooltip-dot--in"></span>Stock In</span>
                        <strong>+${inVal.toLocaleString()}</strong>
                    </div>
                    <div class="sg-inv-tooltip-row">
                        <span class="sg-inv-tooltip-series"><span class="sg-inv-tooltip-dot sg-inv-tooltip-dot--out"></span>Stock Out</span>
                        <strong>-${outVal.toLocaleString()}</strong>
                    </div>
                `;

                const clampedX = Math.max(82, Math.min(layout.width - 82, pIn.x));
                const anchorY = Math.max(layout.pad.t + 16, Math.min(pIn.y, pOut.y));
                tip.style.left = `${clampedX}px`;
                tip.style.top = `${anchorY}px`;
                tip.hidden = false;
                paintDashboardChart();
            };

            const indexFromEvent = (event) => {
                const layout = chartState.layout;
                if (!layout || layout.inPoints.length === 0) return -1;
                const rect = canvas.getBoundingClientRect();
                const x = event.clientX - rect.left;
                if (x < layout.pad.l - 14 || x > layout.width - layout.pad.r + 14) return -1;
                let best = 0;
                let bestDist = Number.POSITIVE_INFINITY;
                layout.inPoints.forEach((p, i) => {
                    const d = Math.abs(p.x - x);
                    if (d < bestDist) {
                        bestDist = d;
                        best = i;
                    }
                });
                return best;
            };

            canvas.addEventListener("mousemove", (event) => showTip(indexFromEvent(event)));
            canvas.addEventListener("mouseleave", hideTip);
            canvas.addEventListener("touchstart", (event) => {
                const touch = event.touches[0];
                if (touch) showTip(indexFromEvent(touch));
            }, { passive: true });
            canvas.addEventListener("touchend", hideTip);
        };

        const applyChartPayload = (payload) => {
            if (!payload) return;
            currentPayload = payload;

            if (rangeLabelEl) rangeLabelEl.textContent = payload.rangeLabel || "";
            if (rangeErrorEl) {
                rangeErrorEl.textContent = payload.error || "";
                rangeErrorEl.hidden = !payload.error;
            }
            const bodyEl = dashRoot.querySelector("[data-inv-dashboard-body]");
            const invalidEl = dashRoot.querySelector("[data-inv-dashboard-invalid]");
            if (invalidEl) invalidEl.hidden = !payload.error;
            if (bodyEl) bodyEl.hidden = Boolean(payload.error);

            form?.querySelectorAll(".sg-dash-preset").forEach((btn) => {
                const isCustomBtn = btn.hasAttribute("data-inv-show-custom");
                const active = isCustomBtn ? payload.preset === "custom" : btn.value === payload.preset;
                btn.classList.toggle("is-active", active);
            });
            customGroup?.classList.toggle("is-collapsed", payload.preset !== "custom");

            const fromInput = form?.querySelector("[name=from]");
            const toInput = form?.querySelector("[name=to]");
            if (fromInput && payload.from) fromInput.value = payload.from;
            if (toInput && payload.to) toInput.value = payload.to;

            if (totalInEl) totalInEl.textContent = `+${(Number(payload.totalStockIn) || 0).toLocaleString()}`;
            if (totalOutEl) totalOutEl.textContent = `-${(Number(payload.totalStockOut) || 0).toLocaleString()}`;
            if (axisNoteEl) {
                const groupingLabel = payload.grouping === "monthly" ? "Monthly totals" : "Daily totals";
                axisNoteEl.textContent = `X-axis: Transaction Date (${groupingLabel}) · Y-axis: Quantity (Units)`;
            }
            if (txCountEl) {
                txCountEl.textContent = `${(Number(payload.transactionsInRange) || 0).toLocaleString()} transaction(s) in selected range`;
            }

            const hasRenderableData = !payload.error && payload.hasData && (payload.labels || []).length > 0;
            if (emptyBox) {
                emptyBox.hidden = Boolean(hasRenderableData);
                const title = emptyBox.querySelector(".sg-inv-chart-empty-title");
                if (title) {
                    title.textContent = payload.error
                        ? "Choose a valid date range to view inventory activity."
                        : "No inventory transactions recorded in this date range.";
                }
            }

            if (!canvas || !frame) return;
            if (!hasRenderableData) {
                chartState.layout = null;
                chartState.activeIndex = null;
                if (chartState.tip) chartState.tip.hidden = true;
                const ctx = canvas.getContext("2d");
                ctx?.clearRect(0, 0, canvas.width, canvas.height);
                return;
            }

            const width = Math.max(canvas.clientWidth, frame.clientWidth, 300);
            const height = canvas.clientHeight || Number(canvas.getAttribute("height")) || 270;
            ensureChartTooltip();
            chartState.layout = computeLayout(payload, width, height);
            paintDashboardChart();
        };

        const showRangeError = (message) => {
            if (rangeErrorEl) {
                rangeErrorEl.textContent = message;
                rangeErrorEl.hidden = false;
            }
        };

        const navigateWithPreset = (preset, from, to) => {
            const url = new URL(window.location.pathname, window.location.origin);
            url.searchParams.set("preset", preset);
            if (preset === "custom") {
                url.searchParams.set("from", from);
                url.searchParams.set("to", to);
            }
            const profile = new URL(window.location.href).searchParams.get("profile");
            if (profile) url.searchParams.set("profile", profile);
            window.location.assign(url);
        };

        dashRoot.querySelector("[data-inv-show-custom]")?.addEventListener("click", () => {
            customGroup?.classList.remove("is-collapsed");
            form?.querySelectorAll(".sg-dash-preset").forEach((btn) => {
                btn.classList.toggle("is-active", btn.hasAttribute("data-inv-show-custom"));
            });
            if (rangeErrorEl) rangeErrorEl.hidden = true;
        });

        form?.addEventListener("submit", (event) => {
            event.preventDefault();
            const submitter = event.submitter;
            const preset = submitter && submitter.name === "preset" ? submitter.value : "custom";
            const from = form.querySelector("[name=from]")?.value ?? "";
            const to = form.querySelector("[name=to]")?.value ?? "";

            if (preset === "custom") {
                if (!from || !to) {
                    showRangeError("Choose a start date and an end date.");
                    return;
                }
                if (to < from) {
                    showRangeError("The end date must be on or after the start date.");
                    return;
                }
            }

            if (rangeErrorEl) rangeErrorEl.hidden = true;
            navigateWithPreset(preset, from, to);
        });

        const initialNode = document.getElementById("sg-inv-chart-data");
        if (initialNode?.textContent) {
            try {
                applyChartPayload(JSON.parse(initialNode.textContent));
            } catch {
                /* ignore malformed initial chart json */
            }
        }

        const repaintChart = () => {
            if (!currentPayload) return;
            requestAnimationFrame(() => applyChartPayload(currentPayload));
        };

        if (frame && typeof ResizeObserver !== "undefined") {
            new ResizeObserver(repaintChart).observe(frame);
        }
        window.addEventListener("resize", repaintChart);
        window.addEventListener("load", repaintChart);
        new MutationObserver(repaintChart).observe(document.documentElement, {
            attributes: true,
            attributeFilter: ["data-theme"]
        });
    }

    // =========================================================================
    // 2. Shared Filter Bar (Products + Transaction History)
    // =========================================================================
    document.querySelectorAll("[data-inv-filter-form]").forEach((filterForm) => {
        const searchInput = filterForm.querySelector("[data-inv-search]");
        const dateFrom = filterForm.querySelector('[data-inv-date-range="from"]');
        const dateTo = filterForm.querySelector('[data-inv-date-range="to"]');
        const dateErrorEl = document.getElementById("sg-inv-date-client-error");

        const showDateError = (msg) => {
            if (!dateErrorEl) return;
            dateErrorEl.textContent = msg || "";
            dateErrorEl.hidden = !msg;
        };

        const datesValid = () => {
            if (!dateFrom?.value || !dateTo?.value) return true;
            return dateFrom.value <= dateTo.value;
        };

        const submitFilters = () => {
            if (!datesValid()) {
                showDateError("End date must be on or after the start date.");
                return;
            }
            showDateError("");
            filterForm.requestSubmit ? filterForm.requestSubmit() : filterForm.submit();
        };

        let searchTimer = 0;
        searchInput?.addEventListener("input", () => {
            window.clearTimeout(searchTimer);
            searchTimer = window.setTimeout(submitFilters, 380);
        });

        filterForm.querySelectorAll("[data-inv-auto-submit]").forEach((control) => {
            control.addEventListener("change", submitFilters);
        });

        filterForm.querySelectorAll("[data-inv-date-range]").forEach((input) => {
            input.addEventListener("change", submitFilters);
        });

        filterForm.addEventListener("submit", (event) => {
            if (!datesValid()) {
                event.preventDefault();
                showDateError("End date must be on or after the start date.");
            }
        });
    });

    // =========================================================================
    // 3. Row Action Dropdown Menus & Activate / Deactivate Confirmation Modal
    // =========================================================================
    const closeAllRowMenus = (except) => {
        document.querySelectorAll("[data-inv-row-menu].is-open").forEach((menu) => {
            if (menu === except) return;
            menu.classList.remove("is-open", "is-up");
            menu.querySelector("[data-inv-menu-toggle]")?.setAttribute("aria-expanded", "false");
            const panel = menu.querySelector(".sg-row-menu-panel");
            if (panel) panel.hidden = true;
        });
        document.querySelectorAll(".sg-inv-table-overflow.has-open-menu").forEach((wrap) => {
            if (!except || !wrap.contains(except)) {
                wrap.classList.remove("has-open-menu");
            }
        });
    };

    document.querySelectorAll("[data-inv-row-menu]").forEach((menu) => {
        const toggle = menu.querySelector("[data-inv-menu-toggle]");
        const panel = menu.querySelector(".sg-row-menu-panel");
        if (!toggle || !panel) return;

        toggle.addEventListener("click", (event) => {
            event.stopPropagation();
            const willOpen = panel.hidden;
            closeAllRowMenus(menu);
            if (!willOpen) {
                menu.classList.remove("is-open", "is-up");
                toggle.setAttribute("aria-expanded", "false");
                panel.hidden = true;
                menu.closest(".sg-inv-table-overflow")?.classList.remove("has-open-menu");
                return;
            }

            const rect = toggle.getBoundingClientRect();
            const row = menu.closest("tr");
            const tbody = row?.parentElement;
            const rowsAbove = row && tbody ? Array.from(tbody.children).indexOf(row) : 0;
            const spaceBelow = window.innerHeight - rect.bottom;
            const shouldFlipUp = rowsAbove >= 1 && spaceBelow < 140;

            menu.classList.toggle("is-up", shouldFlipUp);
            menu.classList.add("is-open");
            toggle.setAttribute("aria-expanded", "true");
            panel.hidden = false;
            if (!shouldFlipUp) {
                menu.closest(".sg-inv-table-overflow")?.classList.add("has-open-menu");
            }
        });

        panel.addEventListener("click", () => closeAllRowMenus(null));
    });

    document.addEventListener("click", (event) => {
        if (!event.target.closest?.("[data-inv-row-menu]")) {
            closeAllRowMenus(null);
        }
    });

    document.addEventListener("keydown", (event) => {
        if (event.key === "Escape") closeAllRowMenus(null);
    });

    const archiveModal = document.getElementById("sg-inv-archive-modal");
    const openArchiveModal = (btn) => {
        if (!archiveModal) return;
        const productId = btn.getAttribute("data-inv-product-id") || "";
        const productName = btn.getAttribute("data-inv-product-name") || "this product";
        const productCode = btn.getAttribute("data-inv-product-code") || "";
        const isDeactivate = btn.getAttribute("data-inv-archive-action") === "true";

        const titleEl = document.getElementById("sg-inv-archive-title");
        const subtitleEl = document.getElementById("sg-inv-archive-subtitle");
        const messageEl = document.getElementById("sg-inv-archive-message");
        const idInput = document.getElementById("sg-inv-archive-product-id");
        const flagInput = document.getElementById("sg-inv-archive-flag");
        const submitBtn = document.getElementById("sg-inv-archive-submit");

        if (idInput) idInput.value = productId;
        if (flagInput) flagInput.value = isDeactivate ? "true" : "false";

        if (isDeactivate) {
            if (titleEl) titleEl.textContent = "Deactivate Product";
            if (subtitleEl) subtitleEl.textContent = "Inactive products remain preserved for audit and transaction history.";
            if (messageEl) {
                messageEl.textContent = `Deactivate "${productName}" (${productCode})? It will be marked inactive and excluded from active inventory totals and new Stock In/Out selections, while all historical transactions stay intact. You can activate it again anytime.`;
            }
            if (submitBtn) {
                submitBtn.textContent = "Deactivate Product";
                submitBtn.className = "sg-btn-danger";
            }
        } else {
            if (titleEl) titleEl.textContent = "Activate Product";
            if (subtitleEl) subtitleEl.textContent = "Return this product to active inventory.";
            if (messageEl) {
                messageEl.textContent = `Activate "${productName}" (${productCode})? It will be included in stock summaries and available for Stock In and Stock Out transactions again.`;
            }
            if (submitBtn) {
                submitBtn.textContent = "Activate Product";
                submitBtn.className = "sg-btn";
            }
        }

        openDialog(archiveModal);
    };

    document.querySelectorAll("[data-inv-archive-open]").forEach((btn) => {
        btn.addEventListener("click", () => openArchiveModal(btn));
    });

    // Products Index page modals
    const productsRoot = document.querySelector("[data-inv-products]");
    if (productsRoot) {
        const createModal = document.getElementById("sg-inv-create-modal");
        const editModal = document.getElementById("sg-inv-edit-modal");
        const productDetailModal = document.getElementById("sg-inv-product-detail-modal");

        const setPdText = (id, value) => {
            const el = document.getElementById(id);
            if (el) el.textContent = value || "—";
        };

        let detailRequestSeq = 0;

        const renderProductHistory = (payload, fallbackCount) => {
            const receivedEl = document.getElementById("sg-inv-pd-received");
            const releasedEl = document.getElementById("sg-inv-pd-released");
            const statusEl = document.getElementById("sg-inv-pd-history-status");
            const wrapEl = document.getElementById("sg-inv-pd-history-wrap");
            const tbody = document.getElementById("sg-inv-pd-history-tbody");

            if (!payload) {
                if (receivedEl) receivedEl.textContent = "—";
                if (releasedEl) releasedEl.textContent = "—";
                if (wrapEl) wrapEl.hidden = true;
                if (tbody) tbody.textContent = "";
                if (statusEl) {
                    statusEl.textContent = fallbackCount > 0
                        ? "Unable to load transaction history right now."
                        : "No inventory transactions have been recorded for this product yet.";
                }
                return;
            }

            const unit = payload.unit || "Unit";
            if (receivedEl) receivedEl.textContent = `+${Number(payload.totalReceivedUnits || 0).toLocaleString()} ${unit}`;
            if (releasedEl) releasedEl.textContent = `-${Number(payload.totalReleasedUnits || 0).toLocaleString()} ${unit}`;

            const txList = Array.isArray(payload.transactions) ? payload.transactions : [];
            const totalTx = Number(payload.totalTransactions || txList.length);
            setPdText("sg-inv-pd-tx-count", totalTx.toLocaleString());

            if (tbody) tbody.textContent = "";
            if (txList.length === 0) {
                if (wrapEl) wrapEl.hidden = true;
                if (statusEl) statusEl.textContent = "No inventory transactions have been recorded for this product yet.";
                return;
            }

            if (statusEl) {
                statusEl.textContent = totalTx > txList.length
                    ? `Showing latest ${txList.length} of ${totalTx.toLocaleString()} recorded transaction(s).`
                    : `Showing ${txList.length} recorded transaction(s).`;
            }

            if (tbody) {
                txList.forEach((tx) => {
                    const tr = document.createElement("tr");

                    const codeTd = document.createElement("td");
                    const codeSpan = document.createElement("span");
                    codeSpan.className = "sg-inv-code";
                    codeSpan.textContent = tx.transactionCode || "—";
                    codeTd.appendChild(codeSpan);
                    tr.appendChild(codeTd);

                    const typeTd = document.createElement("td");
                    const badge = document.createElement("span");
                    badge.className = `sg-badge ${tx.typeBadge || "sg-badge-neutral"}`;
                    badge.textContent = tx.typeLabel || tx.transactionType || "—";
                    typeTd.appendChild(badge);
                    tr.appendChild(typeTd);

                    const isIn = tx.transactionType === "StockIn";
                    const qtyTd = document.createElement("td");
                    const qtySpan = document.createElement("span");
                    qtySpan.className = `sg-inv-qty ${isIn ? "sg-inv-qty--in" : "sg-inv-qty--out"}`;
                    qtySpan.textContent = `${isIn ? "+" : "-"}${Number(tx.quantity || 0).toLocaleString()} ${tx.unit || unit}`;
                    qtyTd.appendChild(qtySpan);
                    tr.appendChild(qtyTd);

                    const balTd = document.createElement("td");
                    balTd.textContent = `${Number(tx.quantityBefore || 0).toLocaleString()} → ${Number(tx.quantityAfter || 0).toLocaleString()}`;
                    tr.appendChild(balTd);

                    const dateTd = document.createElement("td");
                    dateTd.className = "sg-accounts-date";
                    dateTd.textContent = tx.transactionDate || "—";
                    tr.appendChild(dateTd);

                    const procTd = document.createElement("td");
                    procTd.textContent = tx.processedByName || "—";
                    tr.appendChild(procTd);

                    const detTd = document.createElement("td");
                    detTd.className = "sg-inv-truncate";
                    detTd.textContent = tx.detailsText || "—";
                    tr.appendChild(detTd);

                    tbody.appendChild(tr);
                });
            }

            if (wrapEl) wrapEl.hidden = false;
        };

        const openProductDetailModal = async (row) => {
            const raw = row?.getAttribute("data-inv-product-detail");
            if (!raw || !productDetailModal) return;
            let data;
            try {
                data = JSON.parse(raw);
            } catch {
                return;
            }

            setPdText("sg-inv-pd-title", data.productName);
            setPdText("sg-inv-pd-subtitle", `${data.productCode || "—"} · ${data.categoryName || "—"}`);
            setPdText("sg-inv-pd-code", data.productCode);
            setPdText("sg-inv-pd-name", data.productName);
            setPdText("sg-inv-pd-category", data.categoryName);
            setPdText("sg-inv-pd-brand", data.brand);
            setPdText("sg-inv-pd-model", data.model);
            setPdText("sg-inv-pd-serial", data.serialNumber || "—");

            const stockEl = document.getElementById("sg-inv-pd-stock");
            if (stockEl) {
                stockEl.textContent = `${Number(data.quantity).toLocaleString()} ${data.unit || "Unit"}`;
                stockEl.className = "sg-inv-qty";
            }

            setPdText("sg-inv-pd-min-stock", `${Number(data.minimumStockLevel).toLocaleString()} ${data.unit || "Unit"}`);
            setPdText("sg-inv-pd-received", "—");
            setPdText("sg-inv-pd-released", "—");
            setPdText("sg-inv-pd-location", data.location || "—");
            setPdText("sg-inv-pd-tx-count", Number(data.transactionCount || 0).toLocaleString());
            setPdText("sg-inv-pd-created", data.createdAt);
            setPdText("sg-inv-pd-created-by", data.createdByName);
            setPdText("sg-inv-pd-updated", data.updatedAt);
            setPdText("sg-inv-pd-updated-by", data.lastUpdatedByName);
            setPdText("sg-inv-pd-description", data.description || "No additional description provided.");

            const statusEl = document.getElementById("sg-inv-pd-status");
            if (statusEl) {
                statusEl.textContent = "";
                const wrap = document.createElement("span");
                wrap.className = "sg-inv-badges";

                const stockBadge = document.createElement("span");
                stockBadge.className = `sg-badge ${data.stockStatusBadgeClass || "sg-badge-neutral"}`;
                stockBadge.textContent = data.stockStatusLabel || "—";
                wrap.appendChild(stockBadge);

                const activeBadge = document.createElement("span");
                activeBadge.className = `sg-badge ${data.isArchived ? "sg-badge-neutral" : "sg-badge-good"}`;
                activeBadge.textContent = data.isArchived ? "Inactive" : "Active";
                wrap.appendChild(activeBadge);

                statusEl.appendChild(wrap);
            }

            const archivedRow = document.getElementById("sg-inv-pd-archived-row");
            const archivedVal = document.getElementById("sg-inv-pd-archived");
            if (archivedRow && archivedVal) {
                if (data.isArchived && data.archivedAt) {
                    archivedRow.hidden = false;
                    archivedVal.textContent = data.archivedByName
                        ? `${data.archivedAt} (${data.archivedByName})`
                        : data.archivedAt;
                } else {
                    archivedRow.hidden = true;
                    archivedVal.textContent = "";
                }
            }

            const histStatus = document.getElementById("sg-inv-pd-history-status");
            const histWrap = document.getElementById("sg-inv-pd-history-wrap");
            const histBody = document.getElementById("sg-inv-pd-history-tbody");
            if (histWrap) histWrap.hidden = true;
            if (histBody) histBody.textContent = "";
            if (histStatus) histStatus.textContent = "Loading transaction history…";

            openDialog(productDetailModal);

            const reqId = ++detailRequestSeq;
            const url = new URL(window.location.pathname, window.location.origin);
            url.searchParams.set("handler", "ProductDetail");
            url.searchParams.set("productId", String(data.productId));

            try {
                const res = await fetch(url.toString(), {
                    cache: "no-store",
                    headers: { "X-Requested-With": "fetch" }
                });
                if (reqId !== detailRequestSeq) return;
                if (!res.ok) throw new Error("Failed");
                const payload = await res.json();
                if (reqId !== detailRequestSeq) return;
                renderProductHistory(payload, Number(data.transactionCount || 0));
            } catch {
                if (reqId !== detailRequestSeq) return;
                renderProductHistory(null, Number(data.transactionCount || 0));
            }
        };

        productsRoot.addEventListener("click", (event) => {
            if (event.target.closest?.("a, button, [data-inv-row-menu], .sg-secops-col-menu")) return;
            const row = event.target.closest?.("[data-inv-product-row]");
            if (row) {
                closeAllRowMenus(null);
                openProductDetailModal(row);
            }
        });

        productsRoot.addEventListener("keydown", (event) => {
            if (event.key !== "Enter" && event.key !== " ") return;
            if (event.target.closest?.("a, button, [data-inv-row-menu], .sg-secops-col-menu")) return;
            const row = event.target.closest?.("[data-inv-product-row]");
            if (row) {
                event.preventDefault();
                closeAllRowMenus(null);
                openProductDetailModal(row);
            }
        });

        productsRoot.querySelectorAll("[data-inv-create-open]").forEach((btn) => {
            btn.addEventListener("click", () => {
                const err = document.getElementById("sg-inv-create-error");
                if (err) {
                    err.textContent = "";
                    err.hidden = true;
                }
                openDialog(createModal);
                document.getElementById("CreateProductName")?.focus();
            });
        });

        productsRoot.querySelectorAll("[data-inv-edit-open]").forEach((btn) => {
            btn.addEventListener("click", () => {
                const raw = btn.getAttribute("data-inv-product");
                if (!raw || !editModal) return;
                let data;
                try {
                    data = JSON.parse(raw);
                } catch {
                    return;
                }

                const setVal = (id, value) => {
                    const el = document.getElementById(id);
                    if (el) el.value = value ?? "";
                };
                const setText = (id, value) => {
                    const el = document.getElementById(id);
                    if (el) el.textContent = value ?? "";
                };

                setVal("EditProductId", data.productId);
                setVal("EditProductCodeDisplay", data.productCode);
                setVal("EditCurrentQuantityDisplay", data.quantity);
                setVal("EditRowVersionBase64", data.rowVersionBase64);
                setVal("EditProductName", data.productName);
                setVal("EditCategorySelection", String(data.categoryId ?? ""));
                setVal("EditNewCategoryName", "");
                setVal("EditBrand", data.brand);
                setVal("EditModel", data.model);
                setVal("EditSerialNumber", data.serialNumber);
                setVal("EditUnit", data.unit || "Unit");
                setVal("EditMinimumStockLevel", data.minimumStockLevel);
                setVal("EditLocation", data.location);
                setVal("EditDescription", data.description);

                setText("sg-inv-edit-code-text", data.productCode || "—");
                setText("sg-inv-edit-qty-text", `${data.quantity} ${data.unit || "Unit"}`);

                const editCat = document.getElementById("EditCategorySelection");
                if (editCat) syncCategoryToggle(editCat);

                const err = document.getElementById("sg-inv-edit-error");
                if (err) {
                    err.textContent = "";
                    err.hidden = true;
                }

                openDialog(editModal);
                document.getElementById("EditProductName")?.focus();
            });
        });

        const initialModal = productsRoot.getAttribute("data-inv-open-modal");
        if (initialModal === "create") {
            openDialog(createModal);
            const url = new URL(window.location.href);
            if (url.searchParams.has("create")) {
                url.searchParams.delete("create");
                window.history.replaceState(null, "", url);
            }
        } else if (initialModal === "edit") {
            openDialog(editModal);
        }
    }

    // Product Details page edit modal
    const detailRoot = document.querySelector("[data-inv-product-detail]");
    if (detailRoot) {
        const editModal = document.getElementById("sg-inv-edit-modal");
        detailRoot.querySelectorAll("[data-inv-detail-edit-open]").forEach((btn) => {
            btn.addEventListener("click", () => {
                openDialog(editModal);
                document.getElementById("EditProductName")?.focus();
            });
        });
        if (detailRoot.getAttribute("data-inv-open-modal") === "edit") {
            openDialog(editModal);
        }
    }

    // =========================================================================
    // 4. Transaction History — Stock In Modal, Stock Out Modal, Detail & Reversal
    // =========================================================================
    const txRoot = document.querySelector("[data-inv-transactions]");
    if (txRoot) {
        const stockInModal = document.getElementById("sg-inv-stockin-modal");
        const stockOutModal = document.getElementById("sg-inv-stockout-modal");
        const liveBanner = document.getElementById("sg-inv-tx-live-banner");
        const txCard = document.getElementById("sg-inv-tx-card");

        const setBanner = (el, msg) => {
            if (!el) return;
            el.textContent = msg || "";
            el.hidden = !msg;
        };

        const bindStockModal = (mode) => {
            const prefix = mode === "in" ? "stockin" : "stockout";
            const modal = mode === "in" ? stockInModal : stockOutModal;
            const form = document.getElementById(`sg-inv-${prefix}-form`);
            const select = form?.querySelector(`[data-inv-modal-product="${mode}"]`);
            const qtyInput = form?.querySelector(`[data-inv-modal-qty="${mode}"]`);
            const dateInput = document.getElementById(mode === "in" ? "StockInTransactionDate" : "StockOutTransactionDate");
            const reasonSelect = mode === "out" ? document.getElementById("StockOutReason") : null;
            const idempotencyInput = document.getElementById(mode === "in" ? "StockInIdempotencyKey" : "StockOutIdempotencyKey");
            const submitBtn = document.getElementById(`sg-inv-${prefix}-submit`);
            const errorEl = document.getElementById(`sg-inv-${prefix}-error`);
            const warnEl = mode === "out" ? document.getElementById("sg-inv-stockout-warn") : null;
            const qtyHelp = mode === "out" ? document.getElementById("sg-inv-stockout-qty-help") : null;

            const preview = document.getElementById(`sg-inv-${prefix}-preview`);
            const previewCurrent = document.getElementById(`sg-inv-${prefix}-current`);
            const previewMin = document.getElementById(`sg-inv-${prefix}-min`);
            const previewStatus = document.getElementById(`sg-inv-${prefix}-status`);
            const previewAfter = document.getElementById(`sg-inv-${prefix}-after`);

            const getSelectedProduct = () => {
                if (!select || !select.value) return null;
                const opt = select.options[select.selectedIndex];
                if (!opt) return null;
                return {
                    id: select.value,
                    code: opt.getAttribute("data-code") || "",
                    name: opt.getAttribute("data-name") || "",
                    qty: Number.parseInt(opt.getAttribute("data-qty") || "0", 10) || 0,
                    min: Number.parseInt(opt.getAttribute("data-min") || "0", 10) || 0,
                    unit: opt.getAttribute("data-unit") || "Unit",
                    status: opt.getAttribute("data-status") || "",
                    badge: opt.getAttribute("data-badge") || "sg-badge-neutral"
                };
            };

            const parseQty = () => {
                const raw = (qtyInput?.value || "").trim();
                if (!/^\d+$/.test(raw)) return Number.NaN;
                return Number.parseInt(raw, 10);
            };

            const updatePreview = () => {
                const p = getSelectedProduct();
                setBanner(warnEl, "");
                if (!p) {
                    if (preview) preview.hidden = true;
                    if (mode === "out" && qtyInput) qtyInput.max = "100000";
                    if (qtyHelp) qtyHelp.textContent = "Must be greater than zero and not exceed available stock.";
                    return;
                }

                if (preview) preview.hidden = false;
                if (previewCurrent) previewCurrent.textContent = `${p.qty.toLocaleString()} ${p.unit}`;
                if (previewMin) previewMin.textContent = `${p.min.toLocaleString()} ${p.unit}`;
                if (previewStatus) {
                    previewStatus.textContent = "";
                    const badge = document.createElement("span");
                    badge.className = `sg-badge ${p.badge}`;
                    badge.textContent = p.status;
                    previewStatus.appendChild(badge);
                }

                const qty = parseQty();
                if (mode === "in") {
                    if (Number.isFinite(qty) && qty > 0) {
                        if (previewAfter) {
                            previewAfter.textContent = `${(p.qty + qty).toLocaleString()} ${p.unit}`;
                            previewAfter.className = "sg-inv-preview-val sg-inv-preview-val--good";
                        }
                    } else if (previewAfter) {
                        previewAfter.textContent = "—";
                        previewAfter.className = "sg-inv-preview-val";
                    }
                } else {
                    if (qtyInput) qtyInput.max = p.qty > 0 ? String(p.qty) : "1";
                    if (qtyHelp) {
                        qtyHelp.textContent = p.qty === 0
                            ? "This product currently has 0 available units and cannot be released."
                            : `Maximum releasable: ${p.qty.toLocaleString()} ${p.unit}(s).`;
                    }

                    if (p.qty === 0) {
                        if (previewAfter) {
                            previewAfter.textContent = "Unavailable";
                            previewAfter.className = "sg-inv-preview-val sg-inv-preview-val--bad";
                        }
                        setBanner(warnEl, `${p.name} is currently Out of Stock (0 available). Record a Stock In first.`);
                    } else if (Number.isFinite(qty) && qty > p.qty) {
                        if (previewAfter) {
                            previewAfter.textContent = "Insufficient";
                            previewAfter.className = "sg-inv-preview-val sg-inv-preview-val--bad";
                        }
                        setBanner(warnEl, `Requested quantity (${qty.toLocaleString()}) exceeds available stock (${p.qty.toLocaleString()} ${p.unit}).`);
                    } else if (Number.isFinite(qty) && qty > 0) {
                        const after = p.qty - qty;
                        if (previewAfter) {
                            previewAfter.textContent = `${after.toLocaleString()} ${p.unit}`;
                            if (after === 0) {
                                previewAfter.className = "sg-inv-preview-val sg-inv-preview-val--bad";
                                setBanner(warnEl, `Releasing ${qty.toLocaleString()} ${p.unit}(s) will set ${p.name} to Out of Stock (0 remaining).`);
                            } else if (after <= p.min) {
                                previewAfter.className = "sg-inv-preview-val sg-inv-preview-val--warn";
                                setBanner(warnEl, `Releasing ${qty.toLocaleString()} ${p.unit}(s) will bring ${p.name} to Low Stock (${after.toLocaleString()} of min ${p.min.toLocaleString()}).`);
                            } else {
                                previewAfter.className = "sg-inv-preview-val";
                            }
                        }
                    } else if (previewAfter) {
                        previewAfter.textContent = "—";
                        previewAfter.className = "sg-inv-preview-val";
                    }
                }
            };

            select?.addEventListener("change", () => {
                setBanner(errorEl, "");
                updatePreview();
            });
            qtyInput?.addEventListener("input", () => {
                setBanner(errorEl, "");
                updatePreview();
            });

            const resetFormDefaults = (nextKey) => {
                if (!form) return;
                form.reset();
                if (dateInput?.dataset.defaultDate) dateInput.value = dateInput.dataset.defaultDate;
                if (qtyInput) qtyInput.value = "1";
                if (idempotencyInput && nextKey) idempotencyInput.value = nextKey;
                setBanner(errorEl, "");
                setBanner(warnEl, "");
                updatePreview();
            };

            let submitting = false;

            form?.addEventListener("submit", async (event) => {
                event.preventDefault();
                if (submitting) return;

                setBanner(errorEl, "");
                const p = getSelectedProduct();
                if (!p) {
                    setBanner(errorEl, "Select an appliance product.");
                    select?.focus();
                    return;
                }

                const qty = parseQty();
                if (!Number.isFinite(qty) || qty <= 0) {
                    setBanner(errorEl, "Enter a whole number quantity greater than zero.");
                    qtyInput?.focus();
                    return;
                }
                if (qty > 100000) {
                    setBanner(errorEl, "Quantity cannot exceed 100,000 in a single transaction.");
                    qtyInput?.focus();
                    return;
                }
                if (mode === "out" && qty > p.qty) {
                    setBanner(errorEl, `Insufficient stock for ${p.name}. Available: ${p.qty.toLocaleString()} ${p.unit}(s), requested: ${qty.toLocaleString()}.`);
                    qtyInput?.focus();
                    return;
                }
                if (!dateInput?.value) {
                    setBanner(errorEl, "Select a valid transaction date.");
                    dateInput?.focus();
                    return;
                }
                if (dateInput.max && dateInput.value > dateInput.max) {
                    setBanner(errorEl, "Transaction date cannot be in the future.");
                    dateInput?.focus();
                    return;
                }
                if (mode === "out" && !reasonSelect?.value) {
                    setBanner(errorEl, "Select a valid reason for the inventory release.");
                    reasonSelect?.focus();
                    return;
                }

                submitting = true;
                const defaultLabel = mode === "in" ? "Record Stock In" : "Record Stock Out";
                const originalText = submitBtn?.textContent || defaultLabel;
                if (submitBtn) {
                    submitBtn.disabled = true;
                    submitBtn.textContent = "Recording…";
                }

                try {
                    const response = await fetch(form.action, {
                        method: "POST",
                        headers: { "X-Requested-With": "fetch" },
                        body: new FormData(form)
                    });
                    const payload = await response.json().catch(() => null);

                    if (!response.ok || !payload?.ok) {
                        if (payload?.nextIdempotencyKey && idempotencyInput) {
                            idempotencyInput.value = payload.nextIdempotencyKey;
                        }
                        setBanner(errorEl, payload?.message || "Could not record the transaction. Check the details and try again.");
                        return;
                    }

                    if (payload.productOption) {
                        syncProductOptionAcrossModals(payload.productOption);
                    }

                    resetFormDefaults(payload.nextIdempotencyKey);
                    closeDialog(modal);
                    setBanner(liveBanner, payload.message);
                    liveBanner?.scrollIntoView?.({ behavior: "smooth", block: "nearest" });

                    await refreshTransactionTable();
                } catch {
                    setBanner(errorEl, "A network error occurred while saving the transaction. Please try again.");
                } finally {
                    submitting = false;
                    if (submitBtn) {
                        submitBtn.disabled = false;
                        submitBtn.textContent = originalText;
                    }
                }
            });

            return { modal, select, errorEl, updatePreview };
        };

        const syncProductOptionAcrossModals = (optData) => {
            if (!optData) return;
            document.querySelectorAll("[data-inv-modal-product]").forEach((sel) => {
                const mode = sel.getAttribute("data-inv-modal-product");
                const option = Array.from(sel.options).find((o) => o.value === String(optData.productId));
                if (!option) return;

                option.setAttribute("data-qty", String(optData.quantity));
                option.setAttribute("data-status", optData.stockStatusLabel || "");
                option.setAttribute("data-badge", optData.stockStatusBadgeClass || "sg-badge-neutral");

                const avail = mode === "out" && optData.quantity === 0
                    ? "Out of Stock (0 available)"
                    : `Available: ${optData.quantity} ${optData.unit}`;
                option.textContent = `${optData.productCode} — ${optData.productName} (${optData.brand} ${optData.model}) · ${avail}`;
            });
        };

        const refreshTransactionTable = async () => {
            if (!txCard) return;
            try {
                const targetUrl = new URL(window.location.href);
                targetUrl.searchParams.delete("modal");
                targetUrl.searchParams.delete("productId");
                if (targetUrl.searchParams.get("pageNumber") && targetUrl.searchParams.get("pageNumber") !== "1") {
                    targetUrl.searchParams.set("pageNumber", "1");
                    window.history.replaceState(null, "", targetUrl.toString());
                }

                const res = await fetch(targetUrl.toString(), {
                    cache: "no-store",
                    headers: { "X-Requested-With": "fetch" }
                });
                if (!res.ok) throw new Error("Failed");
                const html = await res.text();
                const doc = new DOMParser().parseFromString(html, "text/html");
                const freshCard = doc.getElementById("sg-inv-tx-card");
                if (!freshCard) throw new Error("Missing card");
                txCard.innerHTML = freshCard.innerHTML;
            } catch {
                window.location.reload();
            }
        };

        const stockInCtrl = bindStockModal("in");
        const stockOutCtrl = bindStockModal("out");

        txRoot.querySelectorAll("[data-inv-stockin-open]").forEach((btn) => {
            btn.addEventListener("click", () => {
                setBanner(stockInCtrl.errorEl, "");
                stockInCtrl.updatePreview();
                openDialog(stockInModal);
                stockInCtrl.select?.focus();
            });
        });

        txRoot.querySelectorAll("[data-inv-stockout-open]").forEach((btn) => {
            btn.addEventListener("click", () => {
                setBanner(stockOutCtrl.errorEl, "");
                stockOutCtrl.updatePreview();
                openDialog(stockOutModal);
                stockOutCtrl.select?.focus();
            });
        });

        const initialTxModal = txRoot.getAttribute("data-inv-open-modal");
        if (initialTxModal === "stock-in") {
            stockInCtrl.updatePreview();
            openDialog(stockInModal);
            const url = new URL(window.location.href);
            url.searchParams.delete("modal");
            url.searchParams.delete("productId");
            window.history.replaceState(null, "", url.toString());
        } else if (initialTxModal === "stock-out") {
            stockOutCtrl.updatePreview();
            openDialog(stockOutModal);
            const url = new URL(window.location.href);
            url.searchParams.delete("modal");
            url.searchParams.delete("productId");
            window.history.replaceState(null, "", url.toString());
        }

        // Transaction details modal (delegated on txCard so refreshed rows stay interactive)
        const txModal = document.getElementById("sg-inv-tx-modal");
        const statusNote = document.getElementById("sg-inv-tx-status-note");

        const setText = (id, value) => {
            const el = document.getElementById(id);
            if (el) el.textContent = value || "—";
        };

        const setOptionalRow = (rowId, valId, value) => {
            const row = document.getElementById(rowId);
            const el = document.getElementById(valId);
            if (!row || !el) return;
            if (value) {
                row.hidden = false;
                el.textContent = value;
            } else {
                row.hidden = true;
                el.textContent = "";
            }
        };

        const openTxDetail = (row) => {
            const raw = row.getAttribute("data-inv-tx");
            if (!raw || !txModal) return;
            let tx;
            try {
                tx = JSON.parse(raw);
            } catch {
                return;
            }

            setText("sg-inv-tx-title", `Transaction ${tx.transactionCode}`);
            setText("sg-inv-tx-subtitle", `${tx.typeLabel} · Recorded ${tx.recordedAt}`);
            setText("sg-inv-tx-code", tx.transactionCode);

            const typeEl = document.getElementById("sg-inv-tx-type");
            if (typeEl) {
                typeEl.textContent = "";
                const badge = document.createElement("span");
                badge.className = `sg-badge ${tx.typeBadge}`;
                badge.textContent = tx.typeLabel;
                typeEl.appendChild(badge);
            }

            const prodLink = document.getElementById("sg-inv-tx-product-link");
            if (prodLink) {
                prodLink.textContent = tx.productName;
                prodLink.setAttribute("href", tx.productUrl || "#");
            }
            setText("sg-inv-tx-product-code", tx.productCode);
            setText("sg-inv-tx-category", tx.categoryName);

            const isIn = tx.transactionType === "StockIn";
            const sign = isIn ? "+" : "-";
            const qtyEl = document.getElementById("sg-inv-tx-qty");
            if (qtyEl) {
                qtyEl.textContent = `${sign}${Number(tx.quantity).toLocaleString()} ${tx.unit}`;
                qtyEl.className = `sg-inv-qty ${isIn ? "sg-inv-qty--in" : "sg-inv-qty--out"}`;
            }

            setText("sg-inv-tx-balance", `${Number(tx.quantityBefore).toLocaleString()} → ${Number(tx.quantityAfter).toLocaleString()} ${tx.unit}`);
            setText("sg-inv-tx-date", tx.transactionDate);
            setText("sg-inv-tx-recorded", tx.recordedAt);
            setText("sg-inv-tx-processed", tx.processedBy);
            setOptionalRow("sg-inv-tx-ref-row", "sg-inv-tx-ref", tx.referenceNumber);
            setOptionalRow("sg-inv-tx-recipient-row", "sg-inv-tx-recipient", tx.recipientOrDepartment);
            setOptionalRow("sg-inv-tx-reason-row", "sg-inv-tx-reason", tx.reason);
            setText("sg-inv-tx-remarks", tx.remarks || "No remarks recorded.");

            if (statusNote) {
                if (tx.productIsArchived) {
                    statusNote.hidden = false;
                    statusNote.textContent = "This product is currently inactive in the product catalog.";
                } else {
                    statusNote.hidden = true;
                    statusNote.textContent = "";
                }
            }

            openDialog(txModal);
        };

        txCard?.addEventListener("click", (event) => {
            if (event.target.closest?.("a, button")) return;
            const row = event.target.closest?.("[data-inv-tx-row]");
            if (row) openTxDetail(row);
        });

        txCard?.addEventListener("keydown", (event) => {
            if (event.key !== "Enter" && event.key !== " ") return;
            const row = event.target.closest?.("[data-inv-tx-row]");
            if (row) {
                event.preventDefault();
                openTxDetail(row);
            }
        });
    }
})();
