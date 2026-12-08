// Set up event handlers
const reconnectModal = document.getElementById("components-reconnect-modal");
reconnectModal.addEventListener("components-reconnect-state-changed", handleReconnectStateChanged);

const retryButton = document.getElementById("components-reconnect-button");
retryButton.addEventListener("click", retry);

const resumeButton = document.getElementById("components-resume-button");
resumeButton.addEventListener("click", resume);

// Graceful publish (docs/deploy/graceful-publish.md): say when the drop is an update — the update banner was
// showing, or the site answers 503 (app_offline.htm is up) — and once Blazor gives up retrying, poll /health and
// reload as soon as the site is back. The reload keeps the URL.
const updateNote = document.getElementById("components-update-note");
let healthPoll = null;

function explain() {
    if (document.querySelector(".update-notice-banner")) {
        updateNote.hidden = false;
        return;
    }
    fetch("/health", { cache: "no-store" })
        .then(r => { if (r.status === 503) updateNote.hidden = false; })
        .catch(() => { });
}

function pollHealth() {
    if (healthPoll) return;
    healthPoll = setInterval(() => {
        fetch("/health", { cache: "no-store" })
            .then(r => { if (r.ok) location.reload(); })
            .catch(() => { });
    }, 4000);
}

function stopPolling() {
    if (healthPoll) { clearInterval(healthPoll); healthPoll = null; }
    updateNote.hidden = true;
}

function handleReconnectStateChanged(event) {
    if (event.detail.state === "show") {
        explain();
        reconnectModal.showModal();
    } else if (event.detail.state === "hide") {
        stopPolling();
        reconnectModal.close();
    } else if (event.detail.state === "failed") {
        explain();
        pollHealth();
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    } else if (event.detail.state === "rejected") {
        location.reload();
    }
}

async function retry() {
    document.removeEventListener("visibilitychange", retryWhenDocumentBecomesVisible);

    try {
        // Reconnect will asynchronously return:
        // - true to mean success
        // - false to mean we reached the server, but it rejected the connection (e.g., unknown circuit ID)
        // - exception to mean we didn't reach the server (this can be sync or async)
        const successful = await Blazor.reconnect();
        if (!successful) {
            // We have been able to reach the server, but the circuit is no longer available.
            // We'll reload the page so the user can continue using the app as quickly as possible.
            const resumeSuccessful = await Blazor.resumeCircuit();
            if (!resumeSuccessful) {
                location.reload();
            } else {
                reconnectModal.close();
            }
        }
    } catch (err) {
        // We got an exception, server is currently unavailable
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    }
}

async function resume() {
    try {
        const successful = await Blazor.resumeCircuit();
        if (!successful) {
            location.reload();
        }
    } catch {
        reconnectModal.classList.replace("components-reconnect-paused", "components-reconnect-resume-failed");
    }
}

async function retryWhenDocumentBecomesVisible() {
    if (document.visibilityState === "visible") {
        await retry();
    }
}
