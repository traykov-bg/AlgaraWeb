(() => {
    "use strict";
    const form = document.getElementById("staff-order-form");
    if (!form) return;
    const field = name => form.elements.namedItem(name);
    const storefront = form.dataset.storeStaff !== undefined;
    const scroll = field("ScrollY"), saved = Number(scroll.value);
    const message = storefront && form.querySelector(".staff-error[role=alert]");
    const reviewing = storefront && form.querySelector("[data-staff-review]");
    if (message && !reviewing) message.focus();
    if (!message && !reviewing && Number.isFinite(saved) && saved > 0 && saved <= 1000000)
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
    if (services) {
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
            const add=services.querySelector('[data-offer-action="add-service"]');add.type="button";add.disabled=rows().length>=20;
            form.querySelector("[data-service-subtotal]").textContent=valid?new Intl.NumberFormat(document.documentElement.lang||"bg",{style:"currency",currency:"EUR"}).format(total/100):"—";
        };
        services.addEventListener("click",event=>{
            const button=event.target.closest("[data-offer-action]");if(!button)return;
            event.preventDefault();
            if(button.dataset.offerAction==="add-service"&&rows().length<20){const row=template.content.firstElementChild.cloneNode(true);list.append(row);update();row.querySelector('[data-field="Name"]').focus();}
            else if(button.dataset.offerAction==="remove-service"){button.closest("[data-offer-service]").remove();update();}
            invalidate();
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
    field("CustomerUserN").addEventListener("change", () => {
        const selected = field("CustomerUserN").selectedOptions[0];
        if (!selected?.value && !storefront) return;
        for (const [name, key] of [["ContactName", "contact"], ["Phone", "phone"], ["Email", "email"]])
            field(name).value = selected?.dataset[key] || "";
        invalidate();
    });
    for (const input of form.querySelectorAll("[data-search]")) {
        const results = document.getElementById(input.getAttribute("aria-controls"));
        let timer, controller, sequence = 0;
        const hide = () => { results.hidden = true; input.setAttribute("aria-expanded", "false"); };
        const show = () => { results.hidden = false; input.setAttribute("aria-expanded", "true"); };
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
                        button.formNoValidate = true; button.className = "list-group-item list-group-item-action text-start";
                        button.textContent = (input.dataset.search === "partners" ? (form.dataset.choose || "Избери") + " — " : "") + item.label;
                        if(input.dataset.search === "products") {
                            const row=document.createElement("div"), details=document.createElement("div"), label=document.createElement("div"), stock=document.createElement("div");
                            row.className="d-flex gap-2 align-items-center border-bottom py-2";
                            button.textContent=form.dataset.add || "Добави";button.className="btn btn-sm btn-outline-primary";
                            label.textContent=item.label;stock.textContent=(form.dataset.stock || "Наличност") + ": " + item.stock;
                            stock.className="small text-muted";details.append(label,stock);row.append(button,details);results.append(row);
                        } else results.append(button);
                    }
                    if (!items.length) results.textContent = form.dataset.empty || "Няма съвпадения.";
                    show();
                } catch (error) {
                    if (error.name === "AbortError" || current !== sequence) return;
                    results.textContent = form.dataset.failed || "Търсенето не е достъпно. Опитайте отново."; show();
                }
            }, 250);
        });
        input.addEventListener("keydown", event => {
            if (event.key === "Escape") { ++sequence; controller?.abort(); hide(); }
            if (event.key === "ArrowDown" && !results.hidden) { event.preventDefault(); results.querySelector("button")?.focus(); }
        });
        results.addEventListener("keydown", event => {
            const buttons = [...results.querySelectorAll("button")], index = buttons.indexOf(document.activeElement);
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                event.preventDefault(); buttons[(index + (event.key === "ArrowDown" ? 1 : -1) + buttons.length) % buttons.length]?.focus();
            }
            if (event.key === "Escape") { input.focus(); hide(); }
        });
        if (!storefront && input.dataset.search === "products") input.dispatchEvent(new Event("input"));
        if (storefront) {
            input.addEventListener("focus", () => { if (results.childElementCount) show(); });
        }
        document.addEventListener("click", event => {
            if ((storefront || input.dataset.search !== "products") && event.target !== input &&
                !results.contains(event.target) && !event.target.closest?.("[data-staff-change]")) hide();
        });
    }
})();
