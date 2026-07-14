import { WsClient } from './ws.js';
import { VirtualGrid } from './grid.js';
import { Lightbox } from './lightbox.js';
import { mediaUrl, thumbUrl, metaUrl, debounce, formatSize, formatDuration, plural, extOf, sortEntries } from './util.js';

const $ = (sel) => document.querySelector(sel);

const KIND_ICONS = { dir: '📁', audio: '🎵', video: '🎬', image: '🖼️' };
const KIND_LABELS = { dir: 'Folder', audio: 'Audio', video: 'Video', image: 'Image' };

class App {
    constructor() {
        this.entries = [];
        this.path = '';
        this.parent = '';
        this.query = '';
        this.sort = 'name-asc';
        this.durations = new Map(); // path -> seconds | null | Promise

        this.ws = new WsClient({ onStatus: (up) => this.onConnection(up) });
        this.lightbox = new Lightbox($('#lightbox'), { onCopy: (item) => this.copyLink(item) });
        this.grid = new VirtualGrid($('#gridScroller'), {
            renderCell: (item, el) => this.renderCell(item, el),
        });

        this.bind();
        this.loadTheme();
    }

    bind() {
        $('#goBtn').addEventListener('click', () => this.navigate($('#pathInput').value));
        $('#pathInput').addEventListener('keydown', (e) => {
            if (e.key === 'Enter') this.navigate(e.target.value);
        });
        $('#upBtn').addEventListener('click', () => { if (this.parent) this.navigate(this.parent); });
        $('#searchInput').addEventListener('input', debounce((e) => {
            this.query = e.target.value.trim().toLowerCase();
            this.refresh();
        }, 150));
        $('#sortSelect').addEventListener('change', (e) => {
            this.sort = e.target.value;
            this.refresh();
        });
        $('#themeToggle').addEventListener('click', () => this.toggleTheme());
        $('#gridScroller').addEventListener('scroll', () => this.hideTooltip(), { passive: true });
    }

    async onConnection(up) {
        $('#connBanner').classList.toggle('hidden', up);
        if (!up) return;
        try {
            const res = await this.ws.request('drives');
            this.renderOrigins(res.entries, res.fullAccess);
            if (!this.path && res.entries.length) this.navigate(res.entries[0].path);
            else if (this.path) this.navigate(this.path); // re-sync after reconnect
        } catch (err) {
            this.toast(err.message, 'error');
        }
    }

    renderOrigins(origins, fullAccess) {
        const box = $('#origins');
        box.replaceChildren();
        for (const o of origins) {
            const btn = document.createElement('button');
            btn.className = 'origin-btn';
            btn.dataset.path = o.path;
            btn.textContent = `💾 ${o.name}`;
            btn.addEventListener('click', () => this.navigate(o.path));
            box.appendChild(btn);
        }
        $('#modeBadge').textContent = fullAccess ? 'full access' : 'restricted';
        $('#modeBadge').className = `mode-badge ${fullAccess ? 'full' : 'restricted'}`;
    }

    markActiveOrigin() {
        for (const btn of document.querySelectorAll('.origin-btn')) {
            const p = btn.dataset.path;
            btn.classList.toggle('active',
                this.path.toLowerCase().startsWith(p.toLowerCase()));
        }
    }

    async navigate(path) {
        if (!path || !path.trim()) return;
        const loadingTimer = setTimeout(() => $('#skeleton').classList.remove('hidden'), 120);
        try {
            const res = await this.ws.request('list', { path: path.trim() });
            this.path = res.path;
            this.parent = res.parent;
            this.entries = res.entries;
            $('#pathInput').value = res.path;
            $('#upBtn').disabled = !res.parent;
            this.renderBreadcrumbs(res.path);
            this.markActiveOrigin();
            this.refresh();
        } catch (err) {
            this.toast(err.message, 'error');
        } finally {
            clearTimeout(loadingTimer);
            $('#skeleton').classList.add('hidden');
        }
    }

    // Collapsed: first segment › … › parent › current (full path in title)
    renderBreadcrumbs(path) {
        const box = $('#breadcrumbs');
        box.replaceChildren();
        box.title = path;

        const parts = path.split(/[\\/]/).filter(Boolean);
        const targets = parts.map((_, i) => parts.slice(0, i + 1).join('\\') + '\\');

        let shown = parts.map((label, i) => ({ label, target: targets[i] }));
        if (parts.length > 4) {
            shown = [
                { label: parts[0], target: targets[0] },
                { label: '…', target: null },
                { label: parts[parts.length - 2], target: targets[parts.length - 2] },
                { label: parts[parts.length - 1], target: targets[parts.length - 1] },
            ];
        }

        shown.forEach((seg, i) => {
            if (seg.target) {
                const btn = document.createElement('button');
                btn.className = 'crumb';
                btn.textContent = seg.label;
                btn.addEventListener('click', () => this.navigate(seg.target));
                box.appendChild(btn);
            } else {
                box.appendChild(Object.assign(document.createElement('span'),
                    { className: 'crumb-ellipsis', textContent: '…' }));
            }
            if (i < shown.length - 1) {
                box.appendChild(Object.assign(document.createElement('span'),
                    { className: 'crumb-sep', textContent: '›' }));
            }
        });
    }

    get visible() {
        const filtered = this.query
            ? this.entries.filter((e) => e.name.toLowerCase().includes(this.query))
            : this.entries;
        return sortEntries(filtered, this.sort);
    }

    refresh() {
        const items = this.visible;
        this.grid.setItems(items);
        this.renderStats(items);
        this.renderEmptyState(items);
        this.hideTooltip();
    }

    renderStats(items) {
        const dirs = items.filter((e) => e.dir).length;
        const files = items.length - dirs;
        const size = items.reduce((sum, e) => sum + (e.dir ? 0 : e.size), 0);
        const parts = [];
        if (dirs) parts.push(plural(dirs, 'folder'));
        if (files) parts.push(plural(files, 'file'));
        if (size) parts.push(formatSize(size));
        $('#stats').textContent = parts.join(' · ');
    }

    renderEmptyState(items) {
        const box = $('#emptyState');
        if (items.length) {
            box.classList.add('hidden');
            return;
        }
        box.classList.remove('hidden');
        if (this.query) {
            box.querySelector('.empty-title').textContent = `No matches for “${this.query}”`;
            box.querySelector('.empty-action').classList.remove('hidden');
        } else {
            box.querySelector('.empty-title').textContent = 'No media in this folder';
            box.querySelector('.empty-action').classList.add('hidden');
        }
    }

    clearFilter() {
        $('#searchInput').value = '';
        this.query = '';
        this.refresh();
    }

    metaText(item, duration) {
        const parts = [];
        parts.push(item.dir ? 'Folder' : extOf(item.name) || KIND_LABELS[item.kind]);
        if (!item.dir && item.size) parts.push(formatSize(item.size));
        if (duration) parts.push(formatDuration(duration));
        return parts.join(' · ');
    }

    renderCell(item, el) {
        el.classList.add(item.dir ? 'cell-dir' : 'cell-file');
        el.setAttribute('role', 'button');
        el.setAttribute('aria-label',
            `${item.name}, ${KIND_LABELS[item.kind] ?? 'file'}${item.size ? `, ${formatSize(item.size)}` : ''}`);

        if (!item.dir && (item.kind === 'image' || item.kind === 'video')) {
            const img = document.createElement('img');
            img.className = 'thumb';
            img.decoding = 'async';
            img.alt = item.name;
            img.src = thumbUrl(item.path);
            img.onerror = () => img.replaceWith(this.iconFor(item));
            el.appendChild(img);
        } else {
            el.appendChild(this.iconFor(item));
        }

        const label = document.createElement('div');
        label.className = 'cell-label';

        const text = document.createElement('div');
        text.className = 'cell-text';
        const name = Object.assign(document.createElement('div'),
            { className: 'cell-name', textContent: item.name });
        const meta = Object.assign(document.createElement('div'),
            { className: 'cell-meta', textContent: this.metaText(item) });
        text.append(name, meta);
        label.appendChild(text);

        if (!item.dir) {
            const copy = document.createElement('button');
            copy.className = 'cell-copy';
            copy.title = 'Copy media link';
            copy.setAttribute('aria-label', `Copy media link for ${item.name}`);
            copy.textContent = '🔗';
            copy.addEventListener('click', (e) => {
                e.stopPropagation();
                this.copyLink(item);
            });
            label.appendChild(copy);
        }
        el.appendChild(label);

        if (!item.dir && (item.kind === 'video' || item.kind === 'audio')) {
            this.withDuration(item, (d) => {
                if (meta.isConnected) meta.textContent = this.metaText(item, d);
            });
        }

        el.addEventListener('click', () => {
            this.hideTooltip();
            if (item.dir) {
                this.navigate(item.path);
            } else {
                const files = this.visible.filter((e) => !e.dir);
                this.lightbox.open(files, files.indexOf(item));
            }
        });

        el.addEventListener('mouseenter', () => this.showTooltip(el, item));
        el.addEventListener('mouseleave', () => this.hideTooltip());
        el.addEventListener('focus', () => this.showTooltip(el, item));
        el.addEventListener('blur', () => this.hideTooltip());
    }

    withDuration(item, cb) {
        const cached = this.durations.get(item.path);
        if (cached !== undefined && !(cached instanceof Promise)) { cb(cached); return; }
        const promise = cached instanceof Promise ? cached
            : fetch(metaUrl(item.path))
                .then((r) => (r.ok ? r.json() : { duration: null }))
                .then(({ duration }) => {
                    this.durations.set(item.path, duration);
                    return duration;
                })
                .catch(() => { this.durations.set(item.path, null); return null; });
        this.durations.set(item.path, promise);
        promise.then(cb);
    }

    showTooltip(el, item) {
        const tip = $('#tooltip');
        const rows = [
            ['Name', item.name],
            ['Type', item.dir ? 'Folder' : `${KIND_LABELS[item.kind]} (${extOf(item.name)})`],
        ];
        if (!item.dir) rows.push(['Size', formatSize(item.size) || '0 B']);
        const duration = this.durations.get(item.path);
        if (typeof duration === 'number') rows.push(['Duration', formatDuration(duration)]);

        tip.replaceChildren(...rows.map(([k, v]) => {
            const row = document.createElement('div');
            row.className = 'tip-row';
            row.append(
                Object.assign(document.createElement('span'), { className: 'tip-key', textContent: k }),
                Object.assign(document.createElement('span'), { className: 'tip-val', textContent: v }),
            );
            return row;
        }));

        const r = el.getBoundingClientRect();
        tip.classList.add('show');
        const tr = tip.getBoundingClientRect();
        let left = Math.max(8, Math.min(r.left + r.width / 2 - tr.width / 2, innerWidth - tr.width - 8));
        let top = r.top - tr.height - 8;
        if (top < 8) top = r.bottom + 8;
        tip.style.left = `${left}px`;
        tip.style.top = `${top}px`;

        // Refresh once duration arrives (video/audio hovered before fetch resolved)
        if (!item.dir && (item.kind === 'video' || item.kind === 'audio') && typeof duration !== 'number') {
            this.withDuration(item, () => {
                if (tip.classList.contains('show') && el.matches(':hover, :focus')) this.showTooltip(el, item);
            });
        }
    }

    hideTooltip() {
        $('#tooltip').classList.remove('show');
    }

    // Absolute URL so it can be pasted into a media player (VLC, mpv) on another device.
    async copyLink(item) {
        const url = new URL(mediaUrl(item.path), location.href).href;
        let copied = false;
        try {
            await navigator.clipboard.writeText(url);
            copied = true;
        } catch {
            // Clipboard API unavailable (plain http over LAN/Tailscale) or rejected — fall back
            try {
                const ta = document.createElement('textarea');
                ta.value = url;
                ta.style.cssText = 'position:fixed;opacity:0';
                document.body.appendChild(ta);
                ta.select();
                copied = document.execCommand('copy');
                ta.remove();
            } catch { /* fall through */ }
        }
        this.toast(copied ? `Link copied: ${item.name}` : 'Could not copy link', copied ? 'info' : 'error');
    }

    iconFor(item) {
        return Object.assign(document.createElement('div'),
            { className: 'cell-icon', textContent: KIND_ICONS[item.kind] ?? '📄' });
    }

    toast(message, type = 'info') {
        const el = $('#toast');
        el.textContent = message;
        el.className = `toast show ${type}`;
        clearTimeout(this.toastTimer);
        this.toastTimer = setTimeout(() => el.classList.remove('show'), 4000);
    }

    loadTheme() {
        if (localStorage.getItem('theme') === 'light') document.body.classList.add('light');
    }

    toggleTheme() {
        const light = document.body.classList.toggle('light');
        localStorage.setItem('theme', light ? 'light' : 'dark');
    }
}

const app = new App();
document.querySelector('#emptyState .empty-action').addEventListener('click', () => app.clearFilter());
