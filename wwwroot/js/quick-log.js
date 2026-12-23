(() => {
    const form = document.getElementById('quickLog');
    const goal = form.elements.QuickGoalId;
    goal?.addEventListener('change', () => {
        const feelings = document.getElementById('goalFeeling');
        feelings.disabled = feelings.hidden = !goal.value;
        feelings.querySelectorAll('input').forEach(input => input.checked = false);
        document.getElementById('noteLabel').textContent = goal.value ? 'Remember next time' : 'Session note';
    });

    // A form may be open before midnight and retried after it. Only the first tap sets the day.
    form.addEventListener('submit', () => {
        const now = new Date();
        const local = new Date(now.getTime() - now.getTimezoneOffset() * 60000);
        form.elements.QuickLogDay.value = local.toISOString().slice(0, 10);
    }, { once: true });

    if (!window.fetch || !window.AbortController) return;
    const save = form.querySelector('button[type=submit]');
    const label = save.textContent;
    const status = document.getElementById('quickStatus');
    const journal = document.getElementById('checkJournal');

    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (save.disabled) return;

        // Keep the draft in this tab only. A retry must send the same form ID.
        const body = new FormData(form);
        const controls = form.querySelectorAll('input:enabled, select:enabled, textarea:enabled, button:enabled');
        const showDraft = (message, action) => {
            controls.forEach(control => control.disabled = false);
            status.textContent = message;
            save.textContent = action;
            status.scrollIntoView({ block: 'nearest' });
        };
        controls.forEach(control => control.disabled = true);
        save.textContent = 'Saving...';
        status.textContent = 'Saving your session...';
        journal.hidden = true;
        const controller = new AbortController();
        const timer = setTimeout(() => controller.abort(), 30000);
        try {
            const response = await fetch(form.action, {
                method: 'POST', body, headers: { Accept: 'application/json' },
                redirect: 'manual', signal: controller.signal
            });
            if (response.type === 'opaqueredirect' || [400, 401, 403].includes(response.status)) {
                journal.hidden = false;
                showDraft('Check your sign-in. Copy your note before opening Journal.', label);
                return;
            }
            if ([404, 405].includes(response.status)) {
                journal.hidden = false;
                showDraft('This version cannot confirm the save. Keep this tab open or check Journal.', 'Retry save');
                return;
            }
            if (response.headers.get('Content-Type')?.includes('application/json')) {
                const result = await response.json();
                if (response.ok && result.saved === body.get('QuickLogId')) {
                    status.textContent = 'Saved in your journal.';
                    save.textContent = 'Saved';
                    window.location.replace(form.dataset.today);
                    return;
                }
                if ([409, 422].includes(response.status) && result.errors?.length) {
                    journal.hidden = response.status !== 409;
                    showDraft(result.errors.join(' '), label);
                    if (response.status === 409) save.disabled = true;
                    return;
                }
            }
        } catch (error) {
            if (error.name !== 'AbortError' && !(error instanceof TypeError || error instanceof SyntaxError)) throw error;
        } finally {
            clearTimeout(timer);
        }

        journal.hidden = false;
        showDraft("Couldn't confirm the save. Your draft is here. Reconnect and retry.", 'Retry save');
    });
})();
