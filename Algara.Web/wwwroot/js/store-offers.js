(function () {
    'use strict';

    function reply(form) {
        const agreement = form.querySelector('#agreement');
        const accept = form.querySelector('[value="Accept"]');
        if (agreement && accept) {
            const update = () => { accept.disabled = !agreement.checked; };
            agreement.addEventListener('change', update);
            window.addEventListener('pageshow', update);
            update();
        }

        // Without modal support the disclosure still asks for confirmation before submitting.
        const dialog = form.querySelector('#confirmDecline');
        if (!dialog.showModal) return;
        const trigger = form.querySelector('[data-decline]');
        const fallback = form.querySelector('.ofDecline');
        dialog.append(fallback.querySelector('.ofDialog'));
        fallback.remove();
        trigger.hidden = false;
        trigger.addEventListener('click', () => dialog.showModal());
    }

    function photos(dialog) {
        if (!dialog.showModal) return;
        const photo = dialog.querySelector('img');
        const title = dialog.querySelector('h2');
        const error = dialog.querySelector('[role="alert"]');
        const download = dialog.querySelector('a');
        photo.addEventListener('error', () => {
            if (!dialog.open) return;
            photo.hidden = true;
            error.hidden = false;
        });
        document.querySelectorAll('.ofFile[data-download]').forEach(link => {
            link.addEventListener('click', event => {
                if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button !== 0) return;
                event.preventDefault();
                title.textContent = link.textContent.trim();
                download.href = link.dataset.download;
                error.hidden = true;
                photo.hidden = false;
                photo.src = link.href;
                dialog.showModal();
            });
        });
        dialog.addEventListener('close', () => photo.removeAttribute('src'));
    }

    function privateLink(box) {
        const input = box.querySelector('input');
        const button = box.querySelector('button');
        const status = box.querySelector('[role="status"]');
        input.value = box.querySelector('a').href;
        input.hidden = button.hidden = false;
        button.addEventListener('click', async () => {
            input.select();
            try {
                await navigator.clipboard.writeText(input.value);
                status.textContent = button.dataset.copied;
            } catch {
                input.focus();
                input.select();
                status.textContent = button.dataset.manual;
            }
        });
    }

    const root = document.querySelector('.store-offers');
    if (!root) return;
    const form = root.querySelector('.ofReply');
    if (form) reply(form);
    const photo = root.querySelector('.ofPhotoDialog');
    if (photo) photos(photo);
    const link = root.querySelector('#ofLinkBox');
    if (link) privateLink(link);
    root.querySelectorAll('dialog [data-close]').forEach(button => {
        button.hidden = false;
        button.addEventListener('click', () => button.closest('dialog').close());
    });
})();
