(() => {
    'use strict';
    const map = document.getElementById('ixLocation');
    const showMap = document.getElementById('ixShowMap');
    if (showMap && map?.dataset.src) {
        showMap.hidden = false;
        showMap.addEventListener('click', () => {
            if (map.hidden) {
                map.src = map.dataset.src;
                map.hidden = false;
            }
            map.focus();
            map.scrollIntoView({ block: 'center' });
        });
    }

    const dialog = document.getElementById('ixDialog');
    if (!dialog?.showModal) return;
    const write = document.getElementById('ixWrite');
    const title = document.getElementById('ixDialogTitle');
    const form = document.getElementById('ixForm');
    const fields = document.getElementById('ixFields');
    const confirm = document.getElementById('ixConfirm');
    const failure = document.getElementById('ixFailure');
    const queued = document.getElementById('ixQueued');
    const edit = document.getElementById('ixEdit');
    const send = document.getElementById('ixSend');
    const mail = document.getElementById('ixMail');
    const { Topic, ReplyEmail, Message } = form.elements;
    const heading = title.textContent;
    let sending = false;

    function editMessage() {
        title.textContent = heading;
        fields.hidden = false;
        confirm.hidden = failure.hidden = queued.hidden = true;
        Topic.focus();
    }

    function compose() {
        dialog.showModal();
        editMessage();
    }

    write.addEventListener('click', event => {
        event.preventDefault();
        compose();
    });
    for (const button of dialog.querySelectorAll('[data-close]')) {
        button.addEventListener('click', () => { if (!sending) dialog.close(); });
    }
    dialog.addEventListener('cancel', event => { if (sending) event.preventDefault(); });
    edit.addEventListener('click', editMessage);
    Message.addEventListener('input', () => Message.setCustomValidity(''));

    form.addEventListener('submit', event => {
        event.preventDefault();
        if (fields.hidden) return;
        const text = Message.value.trim();
        if (!text) {
            Message.setCustomValidity(Message.dataset.invalid);
            Message.reportValidity();
            return;
        }
        const email = ReplyEmail.value.trim();
        const topic = Topic.selectedOptions[0].textContent;
        const review = confirm.querySelector('.ixReview');
        review.querySelector('strong').textContent = topic;
        review.querySelector('small').textContent = email;
        review.querySelector('p').textContent = text;
        if (mail) {
            const body = text + '\r\n\r\n' + email;
            mail.href = write.href + '?subject=' + encodeURIComponent(topic) + '&body=' + encodeURIComponent(body);
        }
        title.textContent = title.dataset.preview;
        fields.hidden = true;
        confirm.hidden = false;
        title.focus();
    });

    send?.addEventListener('click', async () => {
        if (sending || confirm.hidden) return;
        sending = send.disabled = edit.disabled = true;
        failure.hidden = true;
        let limited = false;
        try {
            const response = await fetch(form.action, {
                method: 'POST', body: new FormData(form), signal: AbortSignal.timeout(20000)
            });
            limited = response.status === 429;
            if (response.status !== 202 || !(await response.json()).queued) throw new Error();
            form.reset();
            confirm.hidden = true;
            title.textContent = heading;
            queued.hidden = false;
            title.focus();
        } catch {
            const error = failure.querySelector('span');
            error.textContent = limited ? error.dataset.limit : error.dataset.error;
            failure.hidden = false;
        } finally {
            sending = send.disabled = edit.disabled = false;
        }
    });

    const topic = new URLSearchParams(location.search).get('topic');
    if (topic === 'delivery' || topic === 'order') {
        Topic.value = topic;
        compose();
    }
})();
