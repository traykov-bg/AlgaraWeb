(() => {
    'use strict';
    const visible = element => !element.disabled && !element.closest('[hidden]') && element.getClientRects().length > 0;
    const field = Array.from(document.querySelectorAll('.input-validation-error')).find(visible);
    const summary = Array.from(document.querySelectorAll('.validation-summary-errors[tabindex]')).find(visible);
    (field || summary)?.focus();
})();
