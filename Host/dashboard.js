// SPDX-License-Identifier: GPL-3.0-only
export default function (view) {
    const id = '7af1c395-b439-4982-825c-c2afab792496';
    const info = view.querySelector('[data-info]');
    const toggle = view.querySelector('input');
    const pairing = view.querySelector('[data-pairing]');
    const devices = view.querySelector('[data-devices]');
    const save = view.querySelector('button[type=submit]');
    const refresh = view.querySelector('button[type=button]');

    const options = Array.from(view.querySelectorAll('[data-option]'));
    const retention = view.querySelector('[data-retention]');
    const secret = view.querySelector('[data-secret]');
    const health = view.querySelector('[data-health]');
    function showHealth(h) {
        const recent = Object.entries(h.Recent || {}).map(([k, v]) => k + ' ' + v).join(', ') || 'keine';
        const relay = h.LastRelayAt ? 'HTTP ' + h.LastRelayStatus + ' am ' + new Date(h.LastRelayAt * 1000).toLocaleString() : 'noch keine';
        health.textContent = 'Geräte ' + h.Devices + ' · mit Push ' + h.PushDevices + ' · wartend ' + h.Queued +
            (h.OldestWaiting > 300 ? ' (älteste seit ' + Math.round(h.OldestWaiting / 60) + ' min)' : '') +
            ' · letzte 24 h: ' + recent + ' · letzte Antwort des Push-Dienstes: ' + relay +
            (h.PausedFor > 0 ? ' · Zustellung pausiert für ' + Math.ceil(h.PausedFor / 60) + ' min' : '');
    }
    view.querySelector('[data-url]').textContent = ApiClient.getUrl('Jellycloud/v1/seerr');
    const fields = ['notification_type','request_id','requestedBy_jellyfinUserId','media_type','media_tmdbid'];
    // "{{extra}}" is a key, not a value: Seerr replaces it by "extra" with the requested seasons of a series. Without it the
    // plugin cannot tell which seasons were asked for and leaves "first episodes" to the app.
    view.querySelector('[data-template]').textContent = JSON.stringify({ ...Object.fromEntries(
        fields.map(field => [field, '{{' + field + '}}'])), '{{extra}}': [] }, null, 2);
    view.querySelector('[data-key]').onclick = async () => {
        if (!window.confirm('Bisherigen Webhook-Schlüssel ungültig machen? Danach in Seerr ersetzen.')) return;
        try {
            const result = await ApiClient.ajax({type:'POST',dataType:'json',url:ApiClient.getUrl('Jellycloud/v1/admin/webhook-key')});
            secret.textContent = result.Authorization;
        } catch { secret.textContent = 'Erstellung fehlgeschlagen. HTTPS und Administratorrechte prüfen.'; }
    };
    const arrSecret = view.querySelector('[data-arr-secret]');
    const arrEvents = view.querySelector('[data-arr-events]');
    for (const code of view.querySelectorAll('[data-arr]')) code.textContent = ApiClient.getUrl('Jellycloud/v1/arr/' + code.dataset.arr);
    view.querySelector('[data-arr-key]').onclick = async () => {
        if (!window.confirm('Bisherigen Schlüssel ungültig machen? Danach in Radarr und Sonarr ersetzen.')) return;
        try {
            const result = await ApiClient.ajax({type:'POST',dataType:'json',url:ApiClient.getUrl('Jellycloud/v1/admin/arr-key')});
            arrSecret.textContent = result.Authorization;
        } catch { arrSecret.textContent = 'Erstellung fehlgeschlagen. HTTPS und Administratorrechte prüfen.'; }
    };
    const states = { grabbed: 'wird geladen', imported: 'importiert', attention: 'braucht eine manuelle Aktion' };
    async function showArr() {
        try {
            const rows = await ApiClient.getJSON(ApiClient.getUrl('Jellycloud/v1/admin/arr'));
            arrEvents.textContent = rows.length ? 'Zuletzt gemeldet: ' + rows.slice(0, 10).map(row =>
                (row.Media === 'movie' ? 'Film' : 'Serie') + ' TMDB ' + row.Tmdb + ' ' + (states[row.State] || row.State) +
                ' (' + new Date(row.At * 1000).toLocaleString() + ')').join(' · ') : 'Noch keine Meldung von Radarr oder Sonarr.';
        } catch { arrEvents.textContent = ''; }
    }
    const arrQueue = view.querySelector('[data-arr-queue]');
    const queueStates = { queued: 'wartet', downloading: 'lädt', importing: 'wird importiert', attention: 'braucht eine manuelle Aktion' };
    const connections = Array.from(view.querySelectorAll('[data-arr-connection]'));
    async function showConnections() {
        try {
            const data = await ApiClient.getJSON(ApiClient.getUrl('Jellycloud/v1/admin/arr-connections'));
            for (const box of connections) {
                const row = data.Connections.find(item => item.Service === box.dataset.arrConnection);
                const [address, key] = box.querySelectorAll('input');
                address.value = row ? row.Address : '';
                key.value = '';
                box.querySelector('span').textContent = !row ? 'Nicht verbunden.' :
                    !row.Checked ? 'Gespeichert, noch nicht abgefragt.' :
                    row.Failures ? 'Nicht erreichbar (' + row.Failures + ' Versuche), zuletzt ' + new Date(row.Checked * 1000).toLocaleString() :
                    'Verbunden' + (row.Version ? ' · Version ' + row.Version : '') + ' · zuletzt ' + new Date(row.Checked * 1000).toLocaleString();
            }
            arrQueue.textContent = (data.Queue.length ? 'Warteschlange: ' + data.Queue.slice(0, 20).map(row =>
                row.Title + ' (' + (queueStates[row.State] || row.State) + ', ' + row.Percent + ' %)').join(' · ') : 'Warteschlange leer oder nicht gelesen.') +
                ' · Live-Aktivitäten: ' + data.Activities;
        } catch { arrQueue.textContent = ''; }
    }
    for (const box of connections) {
        const service = box.dataset.arrConnection;
        const url = ApiClient.getUrl('Jellycloud/v1/admin/arr-connections/' + service);
        const note = box.querySelector('span');
        box.querySelector('[data-connect]').onclick = async () => {
            const [address, key] = box.querySelectorAll('input');
            try {
                await ApiClient.ajax({ type: 'PUT', url, contentType: 'application/json',
                    data: JSON.stringify({ Address: address.value.trim(), ApiKey: key.value.trim() }) });
                await showConnections();
            } catch { note.textContent = 'Nicht gespeichert. Adresse (HTTPS oder lokales Netz), Schlüssel und HTTPS zu Jellyfin prüfen.'; }
            key.value = '';
        };
        box.querySelector('[data-disconnect]').onclick = async () => {
            if (!window.confirm('Verbindung und gespeicherten API-Schlüssel entfernen?')) return;
            try { await ApiClient.ajax({ type: 'DELETE', url }); await showConnections(); }
            catch { note.textContent = 'Entfernen fehlgeschlagen.'; }
        };
    }
    view.addEventListener('viewhide', () => {
        secret.textContent = ''; arrSecret.textContent = '';
        for (const box of connections) box.querySelectorAll('input')[1].value = '';
    });

    function showDevices(rows) {
        devices.textContent = rows.length ? '' : 'Keine Geräte gekoppelt.';
        for (const row of rows) {
            const item = document.createElement('p');
            item.textContent = 'Konto ' + row.UserId + ' · Gerät ' + row.BindingId.slice(0, 8) +
                ' · ' + new Date(row.RegisteredAt * 1000).toLocaleString() +
                ' · Push ' + (row.PushUntil ? 'bis ' + new Date(row.PushUntil * 1000).toLocaleDateString() : 'aus') + ' ';
            const button = document.createElement('button');
            button.className = 'raised emby-button';
            button.textContent = 'Entfernen';
            button.onclick = async () => {
                if (!window.confirm('Gerätekopplung dauerhaft entfernen?')) return;
                button.disabled = true;
                try {
                    await ApiClient.ajax({ type: 'DELETE', url: ApiClient.getUrl(
                        'Jellycloud/v1/admin/devices/' + encodeURIComponent(row.BindingId)) });
                    await update(false);
                } catch {
                    button.disabled = false;
                    info.textContent = 'Entfernen fehlgeschlagen.';
                }
            };
            const test = document.createElement('button');
            test.className = 'raised emby-button';
            test.textContent = 'Test senden';
            test.onclick = async () => {
                if (!window.confirm('Eine Testmitteilung an dieses Gerät senden?')) return;
                try {
                    await ApiClient.ajax({type:'POST',url:ApiClient.getUrl('Jellycloud/v1/admin/devices/' +
                        encodeURIComponent(row.BindingId) + '/test')});
                    info.textContent = 'Test zur Zustellung vorgemerkt.';
                } catch { info.textContent = 'Push nicht aktiv oder Test bereits vorgemerkt.'; }
            };
            item.append(test,button);
            devices.append(item);
        }
    }

    async function update(write) {
        if (refresh.disabled) return;
        save.disabled = pairing.disabled = toggle.disabled = refresh.disabled = true;
        for (const option of options) option.disabled = true;
        devices.replaceChildren();
        info.textContent = 'Wird geprüft …';
        try {
            const config = await ApiClient.getPluginConfiguration(id);
            if (write) {
                config.EnableDiscovery = toggle.checked;
                config.EnablePairing = pairing.checked;
                for (const option of options) config[option.dataset.option] = option.checked;
                config.StatisticsRetentionDays = Math.min(730, Math.max(7, parseInt(retention.value, 10) || 90));
                await ApiClient.updatePluginConfiguration(id, config);
            }
            for (const option of options) {
                option.checked = !!config[option.dataset.option];
                option.disabled = false;
            }
            retention.value = config.StatisticsRetentionDays || 90;
            toggle.checked = config.EnableDiscovery;
            pairing.checked = config.EnablePairing;
            save.disabled = pairing.disabled = toggle.disabled = false;
            const status = await ApiClient.getJSON(ApiClient.getUrl('Jellycloud/v1/admin/status'));
            await showArr();
            await showConnections();
            try { showHealth(await ApiClient.getJSON(ApiClient.getUrl('Jellycloud/v1/admin/health'))); }
            catch { health.textContent = 'Zustand der Zustellung nicht lesbar.'; }
            if (location.protocol === 'https:') {
                showDevices(await ApiClient.getJSON(ApiClient.getUrl('Jellycloud/v1/admin/devices'), true));
            } else {
                devices.textContent = 'Geräteverwaltung erfordert HTTPS.';
            }
            info.textContent = 'Jellyfin ' + status.ServerVersion + ' · Plugin ' + status.PluginVersion +
                ' · Installation ' + status.InstallationId + ' · ' + (write ? 'Gespeichert' : 'Bereit');
        } catch {
            info.textContent = 'Status nicht bestätigt. Administratorrechte, Plugin-Datenordner und Schlüssel prüfen.';
        } finally {
            refresh.disabled = false;
        }
    }

    view.addEventListener('viewshow', () => update(false));
    refresh.addEventListener('click', () => update(false));
    view.querySelector('form').addEventListener('submit', event => {
        event.preventDefault();
        if (!save.disabled) update(true);
    });
}
