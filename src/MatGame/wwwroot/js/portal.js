// The portal of MatGame: the panels (sign-in, profile) and their forms against the host API (/api/matgame/...).
// The cookie signs in; every change carries the antiforgery token of the page (meta mg-antiforgery, renewed by every answer of the session API).

const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];

let antiforgery = document.querySelector('meta[name="mg-antiforgery"]')?.content ?? '';

async function call(url, { method = 'POST', body } = {}) {
    const response = await fetch(url, {
        method,
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: antiforgery },
        body: body === undefined ? undefined : JSON.stringify(body),
        credentials: 'same-origin',
    });
    const data = await response.json().catch(() => null);
    if (data?.antiforgery) antiforgery = data.antiforgery;
    if (!response.ok) {
        const error = new Error(data?.error ?? `Fehler ${response.status}`);
        error.field = data?.field ?? null;
        throw error;
    }
    return data;
}

function toast(text) {
    const box = $('#mg-toast');
    if (!box) return;
    box.textContent = text;
    box.hidden = false;
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => (box.hidden = true), 3200);
}

// a cover that does not load leaves the card's colour and initial
for (const img of $$('.mg-card__cover img')) {
    const drop = () => img.remove();
    if (img.complete && img.naturalWidth === 0) drop();
    else img.addEventListener('error', drop);
}

// ---------------------------------------------------------------- panels

function open(name) {
    for (const overlay of $$('[data-overlay]')) overlay.hidden = overlay.dataset.overlay !== name;
    const first = $(`[data-overlay="${name}"] form:not([hidden]) input:not([type=hidden])`);
    first?.focus();
}

// set once a panel signed the person in without leaving the page (the sign-in with MatCloud): closing it shows the page signed in
let reloadOnClose = false;

function closeAll() {
    if (reloadOnClose) {
        location.reload();
        return;
    }
    for (const overlay of $$('[data-overlay]')) {
        if (overlay.querySelector('[data-close]')) overlay.hidden = true;
    }
}

for (const button of $$('[data-open]')) button.addEventListener('click', () => open(button.dataset.open));
for (const button of $$('[data-close]')) button.addEventListener('click', closeAll);
for (const overlay of $$('[data-overlay]')) {
    overlay.addEventListener('click', e => {
        if (e.target === overlay && overlay.querySelector('[data-close]')) closeAll();
    });
}
document.addEventListener('keydown', e => {
    if (e.key === 'Escape') closeAll();
});

// the tabs of the sign-in panel
for (const tab of $$('.mg-tab')) {
    tab.addEventListener('click', () => {
        const panel = tab.closest('.mg-panel');
        for (const t of $$('.mg-tab', panel)) t.setAttribute('aria-selected', String(t === tab));
        for (const form of $$('form[data-form]', panel)) form.hidden = form.dataset.form !== tab.dataset.tab;
        $(`form[data-form="${tab.dataset.tab}"] input`, panel)?.focus();
    });
}

// ---------------------------------------------------------------- forms

function values(form) {
    const result = {};
    for (const input of $$('input', form)) if (input.name) result[input.name] = input.value;
    return result;
}

function showError(form, error) {
    const box = $('.mg-error', form);
    for (const input of $$('input', form)) input.removeAttribute('aria-invalid');
    if (error.field) $(`input[name="${error.field}"]`, form)?.setAttribute('aria-invalid', 'true');
    if (box) {
        box.textContent = error.message;
        box.hidden = false;
    } else {
        toast(error.message);
    }
}

for (const form of $$('form[data-api]')) {
    form.addEventListener('submit', async e => {
        e.preventDefault();
        const button = $('button[type=submit]', form);
        button?.setAttribute('disabled', '');
        $('.mg-error', form)?.setAttribute('hidden', '');
        try {
            await call(form.dataset.api, { method: form.dataset.method ?? 'POST', body: values(form) });
            if (form.dataset.done) {
                toast(form.dataset.done);
                form.reset();
                if (form.dataset.reload) setTimeout(() => location.reload(), 900);
                return;
            }
            const back = form.closest('[data-return]')?.dataset.return;
            if (back) location.href = back;
            else location.reload();
        } catch (error) {
            showError(form, error);
        } finally {
            button?.removeAttribute('disabled');
        }
    });
}

for (const button of $$('[data-remove-device]')) {
    button.addEventListener('click', async () => {
        try {
            await call(`/api/matgame/account/devices/${button.dataset.removeDevice}`, { method: 'DELETE' });
            button.closest('li')?.remove();
            toast('Gerät abgemeldet.');
        } catch (error) {
            toast(error.message);
        }
    });
}

// sign out; data-logout may name the page to go to afterwards (the device page: sign in with another account)
for (const button of $$('[data-logout]')) {
    button.addEventListener('click', async () => {
        const next = button.dataset.logout;
        try {
            await call('/api/matgame/session/logout', { body: {} });
        } finally {
            location.href = next && next.startsWith('/') && !next.startsWith('//') ? next : '/';
        }
    });
}

// ---------------------------------------------------------------- MatCloud

// The sign-in with MatCloud: the server starts it and keeps MatCloud's secret; the page opens MatCloud's page with the code (a new tab, opened in the click so
// no pop-up blocker stops it) and asks every few seconds until it is confirmed there. Signed in already, it connects the account.
function goBack(root) {
    const back = root.closest('[data-return]')?.dataset.return;
    if (back) location.href = back;
    else location.reload();
}

function afterCloud(box, answer) {
    const panel = box.closest('.mg-auth');
    if (answer.state === 'created' && panel) {
        // a new account: the name the others see, prefilled with the name in MatCloud
        reloadOnClose = true;
        for (const part of $$('.mg-tabs, form[data-form], [data-cloud], [data-cloud-or], .mg-note', panel)) part.hidden = true;
        const form = $('form[data-form="cloud-name"]', panel);
        form.hidden = false;
        const input = $('input[name="displayName"]', form);
        input.value = answer.account?.name ?? '';
        input.focus();
        input.select();
        return;
    }
    if (answer.state === 'password' && panel) {
        // an account with the same name: its password once, then it is connected
        $('.mg-tab[data-tab="login"]', panel)?.click();
        const form = $('form[data-form="login"]', panel);
        form.hidden = false;
        $('input[name="loginName"]', form).value = answer.loginName;
        $('input[name="cloudAttempt"]', form).value = answer.attempt;
        const hint = $('[data-cloud-hint]', form);
        hint.textContent = `Hier gibt es schon ein Konto „${answer.loginName}“. Gib einmal sein Passwort ein, dann ist es mit MatCloud verbunden.`;
        hint.hidden = false;
        $('input[name="password"]', form).focus();
        return;
    }
    if (answer.state === 'connected') toast('Mit MatCloud verbunden.');
    goBack(box);
}

for (const box of $$('[data-cloud]')) {
    const start = $('[data-cloud-start]', box);
    const wait = $('[data-cloud-wait]', box);
    const error = $(':scope > .mg-error', box);
    let attempt = null;
    let timer = null;

    const reset = message => {
        clearTimeout(timer);
        attempt = null;
        wait.hidden = true;
        start.hidden = false;
        start.removeAttribute('disabled');
        error.hidden = !message;
        error.textContent = message ?? '';
    };

    const poll = async (interval, failures = 0) => {
        if (!attempt) return;
        try {
            const answer = await call('/api/matgame/session/matcloud/poll', { body: { attempt } });
            if (answer.state === 'pending') {
                timer = setTimeout(() => poll(interval), interval);
                return;
            }
            if (answer.state === 'denied' || answer.state === 'expired') {
                reset(answer.error);
                return;
            }
            const done = attempt;
            reset();
            afterCloud(box, { ...answer, attempt: done });
        } catch (e) {
            // a broken line: a few more tries; a refusal of the server: its message
            if ((e instanceof TypeError || /^Fehler 5/.test(e.message)) && failures < 3) timer = setTimeout(() => poll(interval, failures + 1), interval * 2);
            else reset(e.message);
        }
    };

    start.addEventListener('click', async () => {
        start.setAttribute('disabled', '');
        error.hidden = true;
        const tab = window.open('', '_blank');
        try {
            const started = await call('/api/matgame/session/matcloud', { body: {} });
            attempt = started.attempt;
            $('[data-cloud-code]', box).textContent = started.code;
            const link = $('[data-cloud-open]', box);
            link.href = started.url;
            if (tab) {
                tab.opener = null;
                tab.location.href = started.url;
            }
            start.hidden = true;
            wait.hidden = false;
            timer = setTimeout(() => poll(started.interval * 1000), started.interval * 1000);
        } catch (e) {
            tab?.close();
            reset(e.message);
        }
    });

    $('[data-cloud-cancel]', box).addEventListener('click', () => reset());
}

for (const button of $$('[data-cloud-disconnect]')) {
    button.addEventListener('click', async () => {
        try {
            await call('/api/matgame/account/matcloud', { method: 'DELETE' });
            location.reload();
        } catch (error) {
            toast(error.message);
        }
    });
}

// ---------------------------------------------------------------- spotlight and copy

// the spotlight: the dots switch the game; it moves on by itself every 8 s unless the pointer or the focus is in it, or motion is reduced
const spot = $('[data-spot]');
if (spot) {
    const slides = $$('[data-slide]', spot);
    const dots = $$('[data-dot]', spot);
    let current = 0;
    let timer;
    const show = index => {
        current = (index + slides.length) % slides.length;
        slides.forEach((slide, i) => (slide.hidden = i !== current));
        dots.forEach((dot, i) => dot.setAttribute('aria-current', String(i === current)));
    };
    const still = () => matchMedia('(prefers-reduced-motion: reduce)').matches || spot.matches(':hover, :focus-within') || document.hidden;
    const schedule = () => {
        clearInterval(timer);
        if (slides.length > 1) timer = setInterval(() => { if (!still()) show(current + 1); }, 8000);
    };
    dots.forEach((dot, i) => dot.addEventListener('click', () => { show(i); schedule(); }));
    schedule();
}

// copies the server address for the apps
for (const button of $$('[data-copy]')) {
    button.addEventListener('click', async () => {
        try {
            await navigator.clipboard.writeText(button.dataset.copy);
            toast('Adresse kopiert.');
        } catch {
            toast(button.dataset.copy);
        }
    });
}
