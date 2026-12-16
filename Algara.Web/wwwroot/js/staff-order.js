(function initStaffOrder(root, signal) {
    "use strict";
    if (root === document) document.addEventListener("admin:editor", e => initStaffOrder(e.detail.root, e.detail.signal));
    const form = root === document ? root.getElementById("staff-order-form") : root.querySelector("#staff-order-form");
    if (!form) return;
    const field = name => form.elements.namedItem(name);
    const storefront = form.dataset.storeStaff !== undefined;
    const scroll = field("ScrollY"), saved = Number(scroll.value);
    const message = storefront && form.querySelector(".staff-error[role=alert]");
    const reviewing = storefront && form.querySelector("[data-staff-review]");
    if (message && !reviewing) message.focus();
    if (root === document && !message && !reviewing && Number.isFinite(saved) && saved > 0 && saved <= 1000000)
        window.addEventListener("load", () => window.scrollTo(0, saved), { once: true });
    form.addEventListener("submit", event => {
        if (storefront && !event.submitter) {
            event.preventDefault();
            return;
        }
        scroll.value = reviewing ? 0 : Math.round(window.scrollY);
    });
    if (storefront) {
        // The editor is a POST page. Change locale, then post a non-saving command to keep the draft.
        for (const selector of document.querySelectorAll("form.algara-language-selector")) {
            selector.addEventListener("submit", async event => {
                if (!event.submitter) return;
                event.preventDefault();
                const data = new FormData(selector, event.submitter);
                try {
                    const response = await fetch(selector.action, { method: "POST", body: data, redirect: "manual" });
                    if (response.type !== "opaqueredirect" && !response.ok) throw new Error("Language");
                    form.requestSubmit(form.querySelector("[data-staff-refresh]"));
                } catch {
                    const alert = document.createElement("p");
                    alert.setAttribute("role", "alert");
                    alert.className = "staff-error";
                    alert.textContent = form.dataset.languageError;
                    form.prepend(alert);
                }
            });
        }
        if (reviewing) return;
        for (const toggle of form.querySelectorAll("[data-staff-change]")) {
            const panel = document.getElementById(toggle.getAttribute("aria-controls"));
            const input = panel.querySelector("input");
            toggle.addEventListener("click", () => {
                panel.hidden = !panel.hidden;
                toggle.setAttribute("aria-expanded", String(!panel.hidden));
                if (!panel.hidden) {
                    input.focus();
                    if (input.dataset.search === "products") input.dispatchEvent(new Event("input"));
                } else {
                    input.value = "";
                    input.setCustomValidity("");
                }
            });
        }
        const quantities = [...form.querySelectorAll("[data-staff-quantity]")];
        const refresh = form.querySelector("[data-update-quantity]");
        const updateAmounts = () => {
            const changed = quantities.some(input => input.value !== input.defaultValue);
            if (refresh) refresh.hidden = !changed;
            for (const amount of form.querySelectorAll("[data-staff-amount]")) amount.hidden = changed;
        };
        quantities.forEach(input => input.addEventListener("input", updateAmounts));
        updateAmounts();
    }
    const invalidate = () => {
        field("PreviewToken").value = "";
        const agreement = form.querySelector('input[type="checkbox"][name="CustomerAgreed"]');
        if (agreement) agreement.checked = false;
    };
    if (storefront) form.addEventListener("delivery-invalidated", invalidate);
    form.addEventListener("input", event => {
        if (!["CustomerAgreed", "ProductSearch", "PartnerSearch"].includes(event.target.name)) invalidate();
    });
    form.addEventListener("change", event => { if (event.target.tagName === "SELECT") invalidate(); });
    const services = form.querySelector("[data-staff-service-editor]");
    if (services && services.querySelector("[data-offer-services]")) {
        const list = services.querySelector("[data-offer-services]"), template = services.querySelector("[data-service-template]");
        const rows = () => [...list.querySelectorAll("[data-offer-service]")];
        const update = () => {
            let total=0,valid=true;
            rows().forEach((row,index) => {
                for(const input of row.querySelectorAll("[data-field]")) {
                    input.name="Services["+index+"]."+input.dataset.field;
                    input.id="service-"+index+"-"+input.dataset.field;
                }
                for(const label of row.querySelectorAll("[data-label-field]")) label.htmlFor="service-"+index+"-"+label.dataset.labelField;
                const remove=row.querySelector('[data-offer-action="remove-service"]');remove.type="button";remove.value="RemoveService:"+index;
                const amount=row.querySelector('[data-field="Amount"]').value.trim();
                if(!/^\d{1,9}(?:[.,]\d{1,2})?$/.test(amount))valid=false;
                else {const parts=amount.replace(",",".").split(".");total+=Number(parts[0])*100+Number((parts[1]||"").padEnd(2,"0"));}
            });
            for (const action of ["add-service", "add-assembly"]) {
                const add = services.querySelector('[data-offer-action="' + action + '"]');
                if (!add) continue;
                add.type = "button";
                add.disabled = add.dataset.configured === "false" || rows().length >= 20;
            }
            form.querySelector("[data-service-subtotal]").textContent=valid?new Intl.NumberFormat(document.documentElement.lang||"bg",{style:"currency",currency:"EUR"}).format(total/100):"—";
        };
        services.addEventListener("click",event=>{
            const button=event.target.closest("[data-offer-action]");if(!button)return;
            event.preventDefault();
            if (["add-service", "add-assembly"].includes(button.dataset.offerAction) && !button.disabled && rows().length < 20) {
                const row = template.content.firstElementChild.cloneNode(true);
                const name = row.querySelector('[data-field="Name"]');
                if (button.dataset.serviceRole) {
                    row.querySelector('[data-field="ServiceRole"]').value = button.dataset.serviceRole;
                    name.value = button.dataset.productName;
                    row.querySelector('[data-field="Amount"]').value = button.dataset.price;
                }
                list.append(row);
                update();
                name.focus();
            }
            else if(button.dataset.offerAction==="remove-service"){button.closest("[data-offer-service]").remove();update();}
            invalidate();
            form.dispatchEvent(new Event("order-services-changed"));
        });
        services.addEventListener("input",update);
        update();
    }
    const firstError=form.querySelector(".input-validation-error");
    if(firstError)window.requestAnimationFrame(()=>{firstError.focus();firstError.scrollIntoView({block:"center"});});
    if (!storefront) {
        const updateDestination = () => {
            const isOffice = [2,4].includes(Number(field("Destination.Method").value));
            const pickup = Number(field("Destination.Method").value) === 0;
            for (const block of form.querySelectorAll("[data-city]")) block.hidden = pickup;
            for (const block of form.querySelectorAll("[data-staff-office]")) block.hidden = !isOffice;
            for (const block of form.querySelectorAll("[data-staff-address]")) block.hidden = isOffice || pickup;
            field("Destination.PostalCode").required = false;
        };
        updateDestination();
        field("Destination.Method").addEventListener("change", updateDestination);
        for (const control of [field("Destination.Method"), field("Destination.City")]) control.addEventListener("change", () => {
            field("Destination.OfficeCode").replaceChildren(new Option("Изберете офис", ""));
            invalidate();
        });
    }
    const site = form.querySelector("[data-site-required]");
    if (site) {
        const checkSite = () => site.setCustomValidity(site.value ? "" : site.dataset.siteRequired);
        site.addEventListener("change", checkSite);
        checkSite();
    }
    field("CustomerUserN").addEventListener("change", () => {
        if (field("CustomerUserN").dataset.keepContacts === "true") {
            invalidate();
            return;
        }
        const selected = field("CustomerUserN").selectedOptions[0];
        if (!selected?.value && !storefront) return;
        for (const [name, key] of [["ContactName", "contact"], ["Phone", "phone"], ["Email", "email"]])
            field(name).value = selected?.dataset[key] || "";
        invalidate();
    });
    for (const input of form.querySelectorAll("[data-search]")) {
        const id = input.getAttribute("aria-controls");
        const results = root === document ? document.getElementById(id) : root.querySelector("#" + id);
        let timer, controller, sequence = 0;
        signal?.addEventListener("abort", () => { clearTimeout(timer); controller?.abort(); });
        const hide = () => { results.hidden = true; input.setAttribute("aria-expanded", "false"); };
        const show = () => { results.hidden = false; input.setAttribute("aria-expanded", "true"); };
        const picker = !storefront && input.dataset.search === "partners" && form.querySelector("[data-partner-picker]");
        const changePartner = picker && form.querySelector("[data-change-partner]");
        // While choosing a replacement the existing hidden PartnerN is not a confirmed choice.
        // Result buttons use formnovalidate to post the selected partner without saving the draft.
        const checkPartner = () => input.setCustomValidity(picker.hidden ? "" : input.dataset.pickPartner);
        function setPartnerSearch(open) {
            picker.hidden = !open;
            changePartner.textContent = open ? "Отказ" : "Смени";
            changePartner.setAttribute("aria-label", open ? "Отказ от смяната на контрагента" : "Смени контрагента");
            changePartner.setAttribute("aria-expanded", String(open));
            checkPartner();
        }
        function cancelPartnerSearch() {
            ++sequence;
            clearTimeout(timer);
            controller?.abort();
            input.value = "";
            results.replaceChildren();
            hide();
            setPartnerSearch(false);
            changePartner.focus({ preventScroll: true });
        }
        if (picker) {
            checkPartner();
            if (changePartner) {
                setPartnerSearch(!picker.hidden);
                changePartner.addEventListener("click", () => {
                    if (!picker.hidden) { cancelPartnerSearch(); return; }
                    setPartnerSearch(true);
                    input.focus();
                });
            }
            if (!picker.hidden && input.value.trim()) input.focus();
        }
        input.addEventListener("input", () => {
            clearTimeout(timer); controller?.abort(); const current = ++sequence;
            results.replaceChildren(); hide();
            const query = input.value.trim();
            if (storefront && input.dataset.search === "partners")
                input.setCustomValidity(query ? form.dataset.pickPartner : "");
            if (input.dataset.search === "partners" && query.length < 3) return;
            timer = setTimeout(async () => {
                controller = new AbortController();
                const url = new URL(form.dataset.searchUrl, window.location.origin);
                url.searchParams.set("q", query); url.searchParams.set("kind", input.dataset.search);
                try {
                    const response = await fetch(url, { signal: controller.signal, headers: { Accept: "application/json" } });
                    if (!response.ok) throw new Error("Search failed");
                    const items = await response.json();
                    if (current !== sequence) return;
                    results.replaceChildren();
                    for (const item of items) {
                        const button = document.createElement("button");
                        button.type = "submit"; button.name = "command"; button.value = item.command;
                        if (!storefront) button.dataset.adminRefresh = "";
                        button.formNoValidate = true; button.className = "list-group-item list-group-item-action text-start";
                        button.textContent = (input.dataset.search === "partners" ? (form.dataset.choose || "Избери") + " — " : "") + item.label;
                        if(input.dataset.search === "products") {
                            const row=document.createElement("div"), details=document.createElement("div"), label=document.createElement("div"), stock=document.createElement("div");
                            row.className=storefront ? "d-flex gap-2 align-items-center border-bottom py-2" : "oe-result";
                            if (!storefront) row.addEventListener("click", event => { if (!button.contains(event.target)) button.click(); });
                            button.textContent=form.dataset.add || "Добави";button.className="btn btn-sm btn-outline-primary";
                            label.textContent=item.label;stock.textContent=(form.dataset.stock || "Наличност") + ": " + item.stock;
                            stock.className="small text-muted";details.append(label,stock);row.append(button,details);results.append(row);
                        } else results.append(button);
                    }
                    if (!items.length) results.textContent = form.dataset.empty || "Няма съвпадения.";
                    if (storefront || !form.hasAttribute?.("data-staff-editor") || document.activeElement === input) show();
                } catch (error) {
                    if (error.name === "AbortError" || current !== sequence) return;
                    results.textContent = form.dataset.failed || "Търсенето не е достъпно. Опитайте отново."; show();
                }
            }, 250);
        });
        input.addEventListener("keydown", event => {
            if (event.key === "Escape" && changePartner) { event.preventDefault(); cancelPartnerSearch(); return; }
            if (event.key === "Escape" && !results.hidden) { event.preventDefault(); ++sequence; controller?.abort(); hide(); }
            if (event.key === "ArrowDown" && !results.hidden) { event.preventDefault(); results.querySelector("button")?.focus(); }
        });
        results.addEventListener("keydown", event => {
            const buttons = [...results.querySelectorAll("button")], index = buttons.indexOf(document.activeElement);
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                event.preventDefault(); buttons[(index + (event.key === "ArrowDown" ? 1 : -1) + buttons.length) % buttons.length]?.focus();
            }
            if (event.key === "Escape") { event.preventDefault(); if (changePartner) cancelPartnerSearch(); else { input.focus(); hide(); } }
        });
        if (!storefront && (input.dataset.search === "products" || picker && !picker.hidden && input.value.trim())) input.dispatchEvent(new Event("input"));
        input.addEventListener("focus", () => { if (results.childElementCount) show(); });
        document.addEventListener("click", event => {
            if (event.target !== input &&
                !results.contains(event.target) && !event.target.closest?.("[data-staff-change]")) hide();
        }, { signal });
    }
})(document);
