'use strict';

const state = {
  eventId: null,
  pollTimer: null,
  tickTimer: null,
  clockSkew: 0,
  last: null,
  busy: false
};

const el = {
  panel: document.getElementById('panel'),
  eventType: document.getElementById('eventType'),
  eventId: document.getElementById('eventId'),
  endpoint: document.getElementById('endpoint'),
  attempts: document.getElementById('attempts'),
  nextRetry: document.getElementById('nextRetry'),
  statusBadge: document.getElementById('statusBadge'),
  timeline: document.getElementById('timeline'),
  actions: document.getElementById('actions'),
  schedule: document.getElementById('schedule'),
  signatureSample: document.getElementById('signatureSample'),
  scenarios: Array.from(document.querySelectorAll('.scenario'))
};

function escapeHtml(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function shortId(id) {
  return String(id).split('-')[0];
}

function timeOf(value) {
  const date = new Date(value);
  return date.toLocaleTimeString([], { hour12: false });
}

function relative(ms) {
  if (ms <= 0) return 'now';
  const seconds = ms / 1000;
  if (seconds < 10) return seconds.toFixed(1) + 's';
  return Math.round(seconds) + 's';
}

async function api(path, options) {
  const response = await fetch(path, options);
  if (!response.ok) {
    const text = await response.text();
    throw new Error(response.status + ' ' + text.slice(0, 200));
  }
  return response.json();
}

function setBusy(busy) {
  state.busy = busy;
  el.scenarios.forEach(button => { button.disabled = busy; });
}

async function fire(scenario) {
  if (state.busy) return;
  setBusy(true);
  try {
    const result = await api('/demo/fire?scenario=' + encodeURIComponent(scenario), { method: 'POST' });
    state.eventId = result.eventId;
    history.replaceState(null, '', '?event=' + result.eventId);
    await refresh();
    startPolling();
  } catch (error) {
    renderError(error.message);
  } finally {
    setBusy(false);
  }
}

async function refresh() {
  if (!state.eventId) return;
  const data = await api('/demo/state/' + state.eventId);
  state.last = data;
  state.clockSkew = new Date(data.serverNow).getTime() - Date.now();
  render(data);
}

function startPolling() {
  stopPolling();
  state.pollTimer = setInterval(async () => {
    try {
      await refresh();
      const active = state.last && state.last.deliveries.some(d => d.status === 'Pending' || d.status === 'InFlight');
      if (!active) stopPolling();
    } catch (error) {
      console.error(error);
      stopPolling();
    }
  }, 700);
}

function stopPolling() {
  if (state.pollTimer) {
    clearInterval(state.pollTimer);
    state.pollTimer = null;
  }
}

function overallStatus(deliveries) {
  if (!deliveries.length) return 'Pending';
  if (deliveries.some(d => d.status === 'InFlight')) return 'InFlight';
  if (deliveries.some(d => d.status === 'Pending')) return 'Pending';
  if (deliveries.some(d => d.status === 'DeadLettered')) return 'DeadLettered';
  return 'Succeeded';
}

function statusLabel(status) {
  return {
    Pending: 'Waiting to retry',
    InFlight: 'Sending',
    Succeeded: 'Delivered',
    DeadLettered: 'Dead lettered'
  }[status] || status;
}

function render(data) {
  el.panel.hidden = false;

  const delivery = data.deliveries[0];
  const status = overallStatus(data.deliveries);

  el.eventType.textContent = data.event.type;
  el.eventId.textContent = shortId(data.event.id);
  el.endpoint.textContent = delivery ? shortenUrl(delivery.endpointUrl) : 'none';
  el.attempts.textContent = delivery ? delivery.attemptsInSeries + ' / ' + delivery.maxAttempts : '0 / 0';
  el.statusBadge.textContent = statusLabel(status);
  el.statusBadge.className = 'badge ' + status.toLowerCase();

  el.timeline.innerHTML = delivery ? renderTimeline(delivery, data) : '<li class="attempt-detail">No endpoint subscribed to this event.</li>';

  renderActions(delivery, data);
  renderSchedule(data.schedule);
  renderSignatureSample(delivery, data);
  updateCountdown();
}

function renderTimeline(delivery, data) {
  const sink = data.sink[delivery.id] || [];
  const parts = [];

  delivery.attempts.forEach(attempt => {
    const observation = sink.find(o => o.attempt === attempt.attemptNumber);
    const ok = attempt.outcome === 'Succeeded';
    const code = attempt.statusCode ? attempt.statusCode : '—';
    const signatureLine = observation
      ? (observation.signatureVerified
        ? '<span class="ok">signature verified</span> by the subscriber · ' + escapeHtml(trimSignature(observation.signature))
        : '<span class="bad">signature rejected</span> · ' + escapeHtml(observation.reason))
      : 'no signature record from the subscriber';

    const responseLine = attempt.responseSnippet
      ? 'response: ' + escapeHtml(attempt.responseSnippet.slice(0, 160))
      : (attempt.error ? 'error: ' + escapeHtml(attempt.error) : '');

    parts.push(
      '<li class="attempt">' +
        '<span class="attempt-num">#' + attempt.attemptNumber + '</span>' +
        '<div class="attempt-main">' +
          '<div class="attempt-line">' +
            '<span class="chip ' + (ok ? 'ok' : 'err') + '">' + code + '</span>' +
            '<span>' + (ok ? 'accepted' : attempt.outcome === 'HttpError' ? 'rejected' : escapeHtml(attempt.outcome)) + '</span>' +
            '<span class="muted">' + attempt.latencyMs + ' ms</span>' +
            '<span class="muted">at ' + timeOf(attempt.completedAt) + '</span>' +
          '</div>' +
          '<p class="attempt-detail">' + signatureLine + '</p>' +
          (responseLine ? '<p class="attempt-detail">' + responseLine + '</p>' : '') +
        '</div>' +
      '</li>'
    );
  });

  if (delivery.status === 'Pending' && delivery.attempts.length > 0) {
    parts.push(
      '<li class="waiting" id="waiting">' +
        '<span>backoff</span><span id="countdown">…</span>' +
        '<span class="muted">attempt ' + (delivery.attemptsInSeries + 1) + ' of ' + delivery.maxAttempts + '</span>' +
      '</li>'
    );
  }

  return parts.join('');
}

function renderActions(delivery, data) {
  if (!delivery) {
    el.actions.innerHTML = '';
    return;
  }

  if (delivery.status === 'DeadLettered') {
    el.actions.innerHTML =
      '<button class="button" id="replay" type="button">Replay this delivery</button>' +
      '<button class="button secondary" id="again" type="button">Fire another ' + escapeHtml(data.scenario) + ' event</button>';

    document.getElementById('replay').addEventListener('click', async event => {
      const button = event.currentTarget;
      button.disabled = true;
      try {
        await api('/demo/replay/' + delivery.id, { method: 'POST' });
        await refresh();
        startPolling();
      } catch (error) {
        button.disabled = false;
        renderError(error.message);
      }
    });

    document.getElementById('again').addEventListener('click', () => fire(data.scenario));
    return;
  }

  el.actions.innerHTML = '';
}

function renderSchedule(schedule) {
  if (!schedule || !schedule.length) return;
  el.schedule.innerHTML = schedule
    .map(step => '<tr><td>after attempt ' + step.attempt + '</td><td>' + step.delaySeconds + ' s</td></tr>')
    .join('') + '<tr><td>after attempt ' + (schedule.length + 1) + '</td><td>dead letter</td></tr>';
}

function renderSignatureSample(delivery, data) {
  if (!delivery) return;
  const sink = data.sink[delivery.id] || [];
  const observation = sink[sink.length - 1];
  if (!observation) return;
  el.signatureSample.textContent = 'X-Hookline-Signature: ' + trimSignature(observation.signature);
}

function trimSignature(signature) {
  if (!signature) return '…';
  return signature.length > 52 ? signature.slice(0, 52) + '…' : signature;
}

function shortenUrl(url) {
  if (!url) return 'none';
  try {
    const parsed = new URL(url);
    return parsed.host + parsed.pathname;
  } catch {
    return url;
  }
}

function updateCountdown() {
  const data = state.last;
  if (!data) return;
  const delivery = data.deliveries[0];
  if (!delivery) return;

  const serverNow = Date.now() + state.clockSkew;

  if (delivery.status === 'Pending') {
    const remaining = new Date(delivery.nextAttemptAt).getTime() - serverNow;
    el.nextRetry.textContent = remaining > 0 ? 'in ' + relative(remaining) : 'now';
    const countdown = document.getElementById('countdown');
    if (countdown) countdown.textContent = remaining > 0 ? relative(remaining) : 'sending';
  } else if (delivery.status === 'InFlight') {
    el.nextRetry.textContent = 'sending';
  } else if (delivery.status === 'DeadLettered') {
    el.nextRetry.textContent = 'stopped';
  } else {
    el.nextRetry.textContent = 'done';
  }
}

function renderError(message) {
  el.panel.hidden = false;
  el.statusBadge.textContent = 'Error';
  el.statusBadge.className = 'badge deadlettered';
  el.timeline.innerHTML = '<li class="attempt-detail bad">' + escapeHtml(message) + '</li>';
}

el.scenarios.forEach(button => {
  button.addEventListener('click', () => fire(button.dataset.scenario));
});

state.tickTimer = setInterval(updateCountdown, 100);

const params = new URLSearchParams(window.location.search);
const shared = params.get('event');

if (shared) {
  state.eventId = shared;
  refresh().then(() => {
    const active = state.last && state.last.deliveries.some(d => d.status === 'Pending' || d.status === 'InFlight');
    if (active) startPolling();
  }).catch(error => renderError(error.message));
} else {
  // A visitor who just landed should see a finished delivery, not an empty panel.
  fire('healthy');
}
