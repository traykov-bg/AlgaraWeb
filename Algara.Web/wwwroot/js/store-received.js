(function () {
    'use strict';
    const receipt = document.getElementById('receipt');
    if (!receipt) return;

    const print = receipt.querySelector('[data-receipt-print]');
    if (print && typeof window.print === 'function') {
        print.hidden = false;
        print.addEventListener('click', () => window.print());
    }

    // Removing a missing catalogue image reveals the parcel underneath it.
    receipt.querySelectorAll('.rxItem img').forEach(image => {
        image.addEventListener('error', () => image.remove(), { once: true });
        if (image.complete && !image.naturalWidth) image.remove();
    });
})();
