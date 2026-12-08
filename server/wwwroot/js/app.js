import { WsClient } from './ws.js';
import { VirtualGrid } from './grid.js';
import { Lightbox } from './lightbox.js';
import {
    mediaUrl, thumbUrl, metaUrl, debounce,
    formatSize, formatDuration, formatDate, plural, extOf, sortEntries, svgIcon, enableDragScroll,
} from './util.js';

const $ = (sel) => document.querySelector(sel);

const KIND_LABELS = { dir: 'Folder', audio: 'Audio', video: 'Video', image: 'Image' };
const FILTER_DEFS = [
    { key: 'all', label: 'All' },
    { key: 'image', label: 'Images' },
    { key: 'video', label: 'Videos' },
    { key: 'audio', label: 'Audio' },
    { key: 'dir', label: 'Folders' },
];

const finePointer = () => window.matchMedia('(hover: hover) and (pointer: fine)').matches;

class SwissApp {
    constructor() {
        this.entries = [];
        this.path = '';
        this.parent = '';
        this.flat = this.readInitialState().flat;
        this.scannedDirs = 1;
        this.truncated = false;
        this.navToken = 0;
        this.query = '';
        this.kindFilter = 'all';
        this.sort = localStorage.getItem('wgs-sort') || 'name-asc';
        this.view = localStorage.getItem('wgs-view') || 'grid';
        this.density = localStorage.getItem('wgs-density') || 'comfortable';
        this.durations = new Map();
        this.metaControllers = new Map();
        this.deferredInstall = null;
        this.tooltipTimer = null;

        this.mountIcons();
        this.crumbScroll = enableDragScroll($('#breadcrumbsWrap'));
        this.navScroll = enableDragScroll($('#navFilters'));

        this.ws = new WsClient({ onStatus: (up) => this.onConnection(up) });
        this.lightbox = new Lightbox($('#lightbox'), {
            onCopy: (item) => this.copyLink(item),
            getDuration: (item, cb) => this.withDuration(item, cb),
            announce: (msg) => this.announce(msg),
            onOpen: () => {
                // Free the browser's connection pool & server workers immediately for active media
                this.abortAllMetaFetches();
                this.grid.pauseMediaLoading();
            },
            onOpenFolder: (folder) => {
                this.grid.resumeMediaLoading();
                this.flat = false;
                this.kindFilter = 'all';
                this.query = '';
                $('#searchInput').value = '';
                this.syncDisplayControls();
                // Replace the lightbox history entry with the target folder so Back returns cleanly to the flattened view
                this.navigate(folder, { pushHistory: false });
            },
            onClose: ({ fromHistory, suppressHistoryBack, item }) => {
                this.grid.resumeMediaLoading();
                if (!fromHistory && !suppressHistoryBack && history.state?.lb) history.back();
                if (!suppressHistoryBack && item) {
                    const idx = this.visible.indexOf(item);
                    if (idx >= 0) this.grid.focusIndex(idx);
                }
            },
        });

        this.grid = new VirtualGrid($('#gridScroller'), {
            view: this.view,
            density: this.density,
            aspectRatio: 0.72,
            footerHeight: 56,
            listRowHeight: 58,
            gap: 10,
            renderCell: (item, el, idx, ctx) => this.renderCell(item, el, idx, ctx),
            onUnmountCell: (item) => this.abortMetaFetch(item.path),
        });

        this.syncDisplayControls();
        this.loadTheme();
        this.bind();
        this.registerPwa();
    }

    mountIcons() {
        $('#upBtn').appendChild(svgIcon('up', 16));
        $('#editPathBtn').appendChild(svgIcon('path', 15));
        $('#cancelPathBtn').appendChild(svgIcon('close', 15));
        $('#searchIconSlot').appendChild(svgIcon('search', 15));
        $('#flattenIconSlot').appendChild(svgIcon('flatten', 15));
        $('#installBtn').appendChild(svgIcon('install', 16));
        $('#emptyIconSlot').appendChild(svgIcon('folder', 36));

        $('.lb-info-btn').appendChild(svgIcon('info', 18));
        $('.lb-download').appendChild(svgIcon('download', 18));
        $('.lb-share').appendChild(svgIcon('share', 17));
        $('.lb-copy').appendChild(svgIcon('link', 17));
        $('.lb-close').appendChild(svgIcon('close', 19));
        $('.lb-prev').appendChild(svgIcon('prev', 22));
        $('.lb-next').appendChild(svgIcon('next', 22));
    }

    bind() {
        $('#editPathBtn').addEventListener('click', () => this.openPathEditor());
        $('#cancelPathBtn').addEventListener('click', () => this.closePathEditor());
        $('#pathForm').addEventListener('submit', (e) => {
            e.preventDefault();
            const val = $('#pathInput').value.trim();
            this.closePathEditor();
            if (val) this.navigate(val);
        });
        $('#pathInput').addEventListener('keydown', (e) => {
            if (e.key === 'Escape') {
                e.preventDefault();
                this.closePathEditor();
                $('#editPathBtn').focus();
            }
        });

        $('#upBtn').addEventListener('click', () => { if (this.parent) this.navigate(this.parent); });
        $('#flattenBtn').addEventListener('click', () => this.toggleFlatten());

        $('#searchInput').addEventListener('input', debounce((e) => {
            this.query = e.target.value.trim().toLowerCase();
            this.refresh();
        }, 140));

        const sortEl = $('#sortSelect');
        sortEl.value = this.sort;
        sortEl.addEventListener('change', (e) => {
            this.sort = e.target.value;
            localStorage.setItem('wgs-sort', this.sort);
            this.refresh();
        });

        for (const btn of document.querySelectorAll('[data-view]')) {
            btn.addEventListener('click', () => this.setView(btn.dataset.view));
        }
        for (const btn of document.querySelectorAll('[data-density]')) {
            btn.addEventListener('click', () => this.setDensity(btn.dataset.density));
        }

        $('#themeToggle').addEventListener('click', () => this.toggleTheme());
        $('#emptyState .empty-action').addEventListener('click', () => this.resetFilters());

        $('#gridScroller').addEventListener('scroll', () => this.hideTooltip(), { passive: true });
        $('#tooltip').addEventListener('mouseenter', () => clearTimeout(this.tooltipTimer));
        $('#tooltip').addEventListener('mouseleave', () => this.scheduleHideTooltip());

        // Keep current folder visible at right edge of breadcrumb when resizing
        window.addEventListener('resize', debounce(() => {
            this.scrollBreadcrumbsToEnd();
            this.navScroll.update();
        }, 100));

        // Follow system theme changes when the user has not explicitly overridden it
        const mql = window.matchMedia('(prefers-color-scheme: light)');
        mql.addEventListener?.('change', (e) => {
            if (!localStorage.getItem('wgs-theme')) {
                this.applyTheme(e.matches);
            }
        });

        document.addEventListener('keydown', (e) => {
            if (this.lightbox.isOpen()) return;
            if (e.key === 'Escape') {
                this.hideTooltip();
                if (!$('#pathForm').classList.contains('hidden')) this.closePathEditor();
                return;
            }
            const inInput = /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement?.tagName || '');
            if (inInput) return;
            if (e.key === '/') {
                e.preventDefault();
                $('#searchInput').focus();
                $('#searchInput').select();
            } else if (e.key === 'g' || e.key === 'G') {
                e.preventDefault();
                this.openPathEditor();
            } else if (e.key === 'v' || e.key === 'V') {
                e.preventDefault();
                this.setView(this.view === 'grid' ? 'list' : 'grid');
            } else if (e.key === 'f' || e.key === 'F') {
                e.preventDefault();
                this.toggleFlatten();
            } else if (e.altKey && e.key === 'ArrowUp' && this.parent) {
                e.preventDefault();
                this.navigate(this.parent);
            }
        });

        window.addEventListener('popstate', (e) => {
            if (this.lightbox.isOpen()) {
                this.lightbox.close({ fromHistory: true });
                return;
            }
            const targetPath = e.state?.path;
            const targetFlat = Boolean(e.state?.flat);
            if (targetPath && (targetPath !== this.path || targetFlat !== this.flat)) {
                this.flat = targetFlat;
                this.syncDisplayControls();
                this.navigate(targetPath, { pushHistory: false });
            }
        });
    }

    openPathEditor() {
        $('#pathInput').value = this.path;
        $('#breadcrumbsWrap').classList.add('hidden');
        $('#editPathBtn').classList.add('hidden');
        $('#pathForm').classList.remove('hidden');
        $('#pathInput').focus();
        $('#pathInput').select();
    }

    closePathEditor() {
        $('#pathForm').classList.add('hidden');
        $('#breadcrumbsWrap').classList.remove('hidden');
        $('#editPathBtn').classList.remove('hidden');
        this.scrollBreadcrumbsToEnd();
    }

    scrollBreadcrumbsToEnd() {
        const wrap = $('#breadcrumbsWrap');
        if (!wrap) return;
        requestAnimationFrame(() => {
            wrap.scrollLeft = wrap.scrollWidth;
            this.crumbScroll.update();
        });
    }

    registerPwa() {
        if ('serviceWorker' in navigator) {
            navigator.serviceWorker.register('/sw.js').catch(() => {});
        }
        window.addEventListener('beforeinstallprompt', (e) => {
            e.preventDefault();
            this.deferredInstall = e;
            $('#installBtn').hidden = false;
        });
        $('#installBtn').addEventListener('click', async () => {
            if (!this.deferredInstall) return;
            this.deferredInstall.prompt();
            await this.deferredInstall.userChoice;
            this.deferredInstall = null;
            $('#installBtn').hidden = true;
        });
    }

    setView(view) {
        this.view = view;
        localStorage.setItem('wgs-view', view);
        this.syncDisplayControls();
        this.grid.setOptions({ view });
        this.announce(`Switched to ${view === 'list' ? 'index list' : 'grid'} view`);
    }

    setDensity(density) {
        this.density = density;
        localStorage.setItem('wgs-density', density);
        this.syncDisplayControls();
        this.grid.setOptions({ density });
    }

    toggleFlatten() {
        this.flat = !this.flat;
        this.syncDisplayControls();
        if (this.path) this.navigate(this.path, { pushHistory: true });
    }

    syncDisplayControls() {
        for (const btn of document.querySelectorAll('[data-view]')) {
            btn.setAttribute('aria-pressed', String(btn.dataset.view === this.view));
        }
        for (const btn of document.querySelectorAll('[data-density]')) {
            btn.setAttribute('aria-pressed', String(btn.dataset.density === this.density));
            btn.disabled = this.view === 'list';
        }
        const fb = $('#flattenBtn');
        if (fb) {
            fb.setAttribute('aria-pressed', String(this.flat));
            fb.classList.toggle('active', this.flat);
        }
    }

    readInitialState() {
        const params = new URLSearchParams(location.search);
        const urlPath = params.get('path');
        const urlFlat = params.get('flat') === '1';
        if (urlPath) return { path: urlPath, flat: urlFlat };
        if (history.state?.path) return { path: history.state.path, flat: Boolean(history.state.flat) };
        try {
            const raw = sessionStorage.getItem('wg-session-loc');
            if (raw) {
                const parsed = JSON.parse(raw);
                if (parsed?.path) return { path: parsed.path, flat: Boolean(parsed.flat) };
            }
        } catch { /* ignore */ }
        return { path: '', flat: false };
    }

    async onConnection(up) {
        $('#connBanner').classList.toggle('hidden', up);
        if (!up) return;
        try {
            const res = await this.ws.request('drives');
            this.renderOrigins(res.entries, res.fullAccess);
            const initial = this.readInitialState();
            if (!this.path && initial.path) {
                this.flat = initial.flat;
                this.navigate(initial.path, { pushHistory: false });
            } else if (!this.path && res.entries.length) {
                this.navigate(res.entries[0].path, { pushHistory: false });
            } else if (this.path) {
                this.navigate(this.path, { pushHistory: false });
            }
        } catch (err) {
            this.toast(err.message, 'error');
        }
    }

    renderOrigins(origins, fullAccess) {
        const box = $('#origins');
        box.replaceChildren();
        for (const o of origins) {
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'origin-tab';
            btn.dataset.path = o.path;
            btn.append(svgIcon('drive', 14), Object.assign(document.createElement('span'), { textContent: o.name }));
            btn.addEventListener('click', () => this.navigate(o.path));
            box.appendChild(btn);
        }
        const badge = $('#modeBadge');
        badge.hidden = false;
        badge.textContent = fullAccess ? 'All drives' : 'Scoped';
        badge.className = `mode-badge ${fullAccess ? 'full' : 'restricted'}`;
        requestAnimationFrame(() => this.navScroll.update());
    }

    markActiveOrigin() {
        for (const btn of document.querySelectorAll('.origin-tab')) {
            const p = btn.dataset.path;
            btn.classList.toggle('active', this.path.toLowerCase().startsWith(p.toLowerCase()));
        }
    }

    async navigate(path, { pushHistory = true } = {}) {
        if (!path || !path.trim()) return;
        const token = ++this.navToken;
        const wantFlat = this.flat;
        const loadingTimer = setTimeout(() => {
            if (token === this.navToken) $('#skeleton').classList.remove('hidden');
        }, 120);
        try {
            const res = await this.ws.request('list', { path: path.trim(), flat: wantFlat });
            if (token !== this.navToken) return;
            const changed = res.path !== this.path || Boolean(res.flat) !== wantFlat;
            this.path = res.path;
            this.parent = res.parent;
            this.entries = res.entries;
            this.flat = Boolean(res.flat);
            this.scannedDirs = res.scannedDirs || 1;
            this.truncated = Boolean(res.truncated);
            if (changed || (this.flat && this.kindFilter === 'dir')) this.kindFilter = 'all';

            $('#pathInput').value = res.path;
            $('#upBtn').disabled = !res.parent;
            this.syncDisplayControls();
            this.renderBreadcrumbs(res.path);
            this.markActiveOrigin();
            this.refresh();

            // Keep the URL strictly at "/" so folder paths are never written to browser history or sync,
            // while preserving in-tab Back button navigation via ephemeral history.state + sessionStorage.
            const state = { path: res.path, flat: this.flat };
            try { sessionStorage.setItem('wg-session-loc', JSON.stringify(state)); } catch { /* ignore */ }
            if (pushHistory) history.pushState(state, '', '/');
            else history.replaceState(state, '', '/');

            if (this.truncated) {
                this.toast(`Showing first ${res.entries.length.toLocaleString()} media files (flatten limit reached)`, 'info');
            }

            this.announce(this.flat
                ? `Flattened ${res.path}, ${plural(res.entries.length, 'media file')} across ${plural(this.scannedDirs, 'folder')}`
                : `Opened ${res.path}, ${plural(res.entries.length, 'entry')}`);
        } catch (err) {
            if (token !== this.navToken || err.cancelled) return;
            this.toast(err.message, 'error');
        } finally {
            clearTimeout(loadingTimer);
            if (token === this.navToken) $('#skeleton').classList.add('hidden');
        }
    }

    // Full path segments (no opaque "..." truncation) — wheel or drag horizontally when long
    renderBreadcrumbs(path) {
        const box = $('#breadcrumbs');
        box.replaceChildren();
        box.title = path;
        const parts = path.split(/[\\/]/).filter(Boolean);
        const targets = parts.map((_, i) => parts.slice(0, i + 1).join('\\') + '\\');

        parts.forEach((label, i) => {
            const li = document.createElement('li');
            li.className = 'crumb-item';
            const isLast = i === parts.length - 1;
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = `crumb${isLast ? ' current' : ''}`;
            btn.textContent = label;
            if (isLast) btn.setAttribute('aria-current', 'page');
            btn.addEventListener('click', () => this.navigate(targets[i]));
            li.appendChild(btn);

            if (!isLast) {
                li.appendChild(Object.assign(document.createElement('span'),
                    { className: 'crumb-sep', textContent: '/', 'aria-hidden': 'true' }));
            }
            box.appendChild(li);
        });

        this.scrollBreadcrumbsToEnd();
    }

    get queryMatched() {
        if (!this.query) return this.entries;
        return this.entries.filter((e) =>
            e.name.toLowerCase().includes(this.query) ||
            (e.relDir && e.relDir.toLowerCase().includes(this.query)));
    }

    get visible() {
        let list = this.queryMatched;
        if (this.kindFilter !== 'all') list = list.filter((e) => e.kind === this.kindFilter);
        return sortEntries(list, this.sort);
    }

    refresh() {
        const matched = this.queryMatched;
        const list = this.kindFilter === 'all' ? matched : matched.filter((e) => e.kind === this.kindFilter);
        const items = sortEntries(list, this.sort);
        this.renderTypeTabs(matched);
        this.grid.setItems(items);
        this.renderStats(items);
        this.renderEmptyState(items);
        this.hideTooltip();
    }

    renderTypeTabs(source = this.queryMatched) {
        const counts = { all: source.length, image: 0, video: 0, audio: 0, dir: 0 };
        for (const e of source) if (counts[e.kind] !== undefined) counts[e.kind]++;

        const box = $('#typeTabs');
        box.replaceChildren();
        for (const f of FILTER_DEFS) {
            if (f.key !== 'all' && counts[f.key] === 0 && this.kindFilter !== f.key) continue;
            const active = this.kindFilter === f.key;
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = `type-tab${active ? ' active' : ''}`;
            btn.setAttribute('aria-pressed', String(active));
            btn.append(
                Object.assign(document.createElement('span'), { textContent: f.label }),
                Object.assign(document.createElement('span'), { className: 'tab-count', textContent: String(counts[f.key]) }),
            );
            btn.addEventListener('click', () => {
                this.kindFilter = f.key;
                this.refresh();
                this.announce(`Showing ${f.label}, ${plural(this.visible.length, 'item')}`);
            });
            box.appendChild(btn);
        }
        requestAnimationFrame(() => this.navScroll.update());
    }

    renderStats(items) {
        const dirs = items.filter((e) => e.dir).length;
        const files = items.length - dirs;
        const size = items.reduce((sum, e) => sum + (e.dir ? 0 : e.size), 0);
        const parts = [];
        if (this.flat) {
            parts.push(`${plural(files, 'file')} across ${plural(this.scannedDirs, 'folder')}`);
        } else {
            if (dirs) parts.push(plural(dirs, 'dir'));
            if (files) parts.push(plural(files, 'file'));
        }
        if (size) parts.push(formatSize(size));
        const suffix = this.flat ? (this.truncated ? ' — flattened (capped)' : ' — flattened') : ' — end of folder';
        this.grid.endNote.textContent = parts.length ? `${parts.join('  /  ')}${suffix}` : 'End of folder';
    }

    renderEmptyState(items) {
        const box = $('#emptyState');
        if (items.length) { box.classList.add('hidden'); return; }
        box.classList.remove('hidden');
        const hasFilter = Boolean(this.query) || this.kindFilter !== 'all';
        if (hasFilter) {
            box.querySelector('.empty-title').textContent = 'No matching entries';
            box.querySelector('.empty-desc').textContent = this.query
                ? `No entries matched “${this.query}” in this directory.`
                : 'No entries match the active media filter.';
            box.querySelector('.empty-action').classList.remove('hidden');
        } else {
            box.querySelector('.empty-title').textContent = 'Directory contains no supported media';
            box.querySelector('.empty-desc').textContent = 'Select a subdirectory or enter another server path above.';
            box.querySelector('.empty-action').classList.add('hidden');
        }
    }

    resetFilters() {
        $('#searchInput').value = '';
        this.query = '';
        this.kindFilter = 'all';
        this.refresh();
    }

    renderCell(item, el, index, { view, isActive, thumbSize }) {
        el.classList.add(item.dir ? 'cell-dir' : `cell-${item.kind}`);

        const openBtn = document.createElement('button');
        openBtn.type = 'button';
        openBtn.className = 'cell-open';
        openBtn.tabIndex = isActive ? 0 : -1;
        openBtn.setAttribute('aria-label',
            `${item.name}, ${KIND_LABELS[item.kind] ?? 'file'}${item.size ? `, ${formatSize(item.size)}` : ''}`);

        const mediaBox = document.createElement('div');
        mediaBox.className = 'cell-media';

        if (!item.dir && (item.kind === 'image' || item.kind === 'video')) {
            const img = document.createElement('img');
            img.className = 'thumb';
            img.decoding = 'async';
            img.loading = 'lazy';
            img.fetchPriority = 'low';
            img.alt = '';
            const url = thumbUrl(item.path, thumbSize);
            if (this.grid.paused) {
                img.dataset.deferredSrc = url;
            } else {
                img.src = url;
            }
            img.onload = () => img.classList.add('loaded');
            img.onerror = () => img.replaceWith(this.iconBox(item));
            mediaBox.appendChild(img);
        } else {
            mediaBox.appendChild(this.iconBox(item));
        }

        const cachedDur = (!item.dir && (item.kind === 'video' || item.kind === 'audio'))
            ? (typeof this.durations.get(item.path) === 'number' ? this.durations.get(item.path) : null)
            : null;

        let durTag = null;
        if (view === 'grid' && !item.dir && (item.kind === 'video' || item.kind === 'audio')) {
            durTag = document.createElement('span');
            durTag.className = 'media-tag';
            durTag.setAttribute('aria-hidden', 'true');
            durTag.append(
                svgIcon(item.kind === 'video' ? 'play' : 'audio', 10),
                Object.assign(document.createElement('span'), {
                    className: 'media-tag-text',
                    textContent: cachedDur ? formatDuration(cachedDur) : (item.kind === 'video' ? 'VID' : 'AUD'),
                }),
            );
            mediaBox.appendChild(durTag);
        }

        const info = document.createElement('div');
        info.className = 'cell-info';

        const name = Object.assign(document.createElement('span'), {
            className: 'cell-name',
            textContent: item.name,
        });

        const spec = document.createElement('span');
        spec.className = 'cell-spec';
        const kindTag = Object.assign(document.createElement('span'), {
            className: 'ext-tag',
            textContent: item.dir ? 'DIR' : (extOf(item.name) || KIND_LABELS[item.kind]),
        });
        const sizeEl = Object.assign(document.createElement('span'), {
            className: 'spec-size',
            textContent: !item.dir && item.size ? formatSize(item.size) : '',
        });
        const durEl = Object.assign(document.createElement('span'), {
            className: 'spec-dur',
            textContent: cachedDur ? formatDuration(cachedDur) : '',
        });
        spec.append(kindTag, sizeEl, durEl);

        if (view === 'list') {
            if (item.relDir) {
                const nameWrap = document.createElement('span');
                nameWrap.className = 'cell-name-stack';
                const rel = Object.assign(document.createElement('span'), {
                    className: 'cell-rel',
                    textContent: item.relDir,
                });
                nameWrap.append(name, rel);
                const dateEl = Object.assign(document.createElement('span'), {
                    className: 'spec-date',
                    textContent: formatDate(item.mtime),
                });
                info.append(nameWrap, spec, dateEl);
            } else {
                const dateEl = Object.assign(document.createElement('span'), {
                    className: 'spec-date',
                    textContent: formatDate(item.mtime),
                });
                info.append(name, spec, dateEl);
            }
        } else {
            info.append(name, spec);
        }

        openBtn.append(mediaBox, info);
        openBtn.addEventListener('focus', () => this.grid.updateRovingTabindex(index));
        openBtn.addEventListener('click', () => {
            this.hideTooltip();
            if (item.dir) {
                this.navigate(item.path);
            } else {
                const files = this.visible.filter((e) => !e.dir);
                const idx = files.indexOf(item);
                if (idx >= 0) {
                    history.pushState({ path: this.path, flat: this.flat, lb: true }, '', '/');
                    this.lightbox.open(files, idx, openBtn);
                }
            }
        });
        el.appendChild(openBtn);

        if (!item.dir) {
            const copy = document.createElement('button');
            copy.type = 'button';
            copy.className = 'cell-copy';
            copy.title = 'Copy media link';
            copy.setAttribute('aria-label', `Copy media link for ${item.name}`);
            copy.appendChild(svgIcon('link', 14));
            copy.addEventListener('click', (e) => {
                e.stopPropagation();
                this.copyLink(item);
            });
            el.appendChild(copy);
        }

        if (!item.dir && (item.kind === 'video' || item.kind === 'audio') && cachedDur === null) {
            this.withDuration(item, (d) => {
                if (!d) return;
                const fmt = formatDuration(d);
                durEl.textContent = fmt;
                if (durTag) {
                    const txt = durTag.querySelector('.media-tag-text');
                    if (txt) txt.textContent = fmt;
                }
            });
        }

        el.addEventListener('mouseenter', () => {
            if (!finePointer()) return;
            clearTimeout(this.tooltipTimer);
            this.tooltipTimer = setTimeout(() => this.showTooltip(el, item), 340);
        });
        el.addEventListener('mouseleave', () => this.scheduleHideTooltip());
    }

    iconBox(item) {
        const box = document.createElement('div');
        box.className = `cell-icon kind-${item.kind}`;
        box.appendChild(svgIcon(item.kind === 'dir' ? 'folder' : item.kind, 30));
        return box;
    }

    abortMetaFetch(path) {
        const ctrl = this.metaControllers.get(path);
        if (ctrl) {
            ctrl.abort();
            this.metaControllers.delete(path);
        }
    }

    abortAllMetaFetches() {
        for (const ctrl of this.metaControllers.values()) ctrl.abort();
        this.metaControllers.clear();
    }

    withDuration(item, cb) {
        const cached = this.durations.get(item.path);
        if (cached !== undefined && !(cached instanceof Promise)) { cb(cached); return; }
        let promise = cached instanceof Promise ? cached : null;
        if (!promise) {
            const ctrl = new AbortController();
            this.metaControllers.set(item.path, ctrl);
            promise = fetch(metaUrl(item.path), { signal: ctrl.signal, priority: 'low' })
                .then((r) => (r.ok ? r.json() : { duration: null }))
                .then(({ duration }) => {
                    this.metaControllers.delete(item.path);
                    this.durations.set(item.path, duration);
                    return duration;
                })
                .catch((err) => {
                    this.metaControllers.delete(item.path);
                    if (err?.name === 'AbortError') {
                        this.durations.delete(item.path);
                        return null;
                    }
                    this.durations.set(item.path, null);
                    return null;
                });
            this.durations.set(item.path, promise);
        }
        promise.then(cb);
    }

    showTooltip(el, item) {
        const tip = $('#tooltip');
        const rows = [
            ['Name', item.name],
            ['Format', item.dir ? 'Directory' : `${KIND_LABELS[item.kind]} / ${extOf(item.name)}`],
        ];
        if (item.relDir) rows.push(['Folder', item.relDir]);
        if (!item.dir) rows.push(['Size', formatSize(item.size) || '0 B']);
        const duration = this.durations.get(item.path);
        if (typeof duration === 'number') rows.push(['Length', formatDuration(duration)]);
        if (item.mtime) rows.push(['Modified', formatDate(item.mtime)]);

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
        const scrollerTop = $('#gridScroller').getBoundingClientRect().top;
        tip.classList.add('show');
        const tr = tip.getBoundingClientRect();
        const left = Math.max(10, Math.min(r.left + r.width / 2 - tr.width / 2, innerWidth - tr.width - 10));
        let top = r.top - tr.height - 8;
        if (top < scrollerTop + 8) top = r.bottom + 8;
        tip.style.left = `${left}px`;
        tip.style.top = `${top}px`;
    }

    scheduleHideTooltip() {
        clearTimeout(this.tooltipTimer);
        this.tooltipTimer = setTimeout(() => this.hideTooltip(), 140);
    }

    hideTooltip() {
        clearTimeout(this.tooltipTimer);
        $('#tooltip').classList.remove('show');
    }

    async copyLink(item) {
        const url = new URL(mediaUrl(item.path), location.href).href;
        let copied = false;
        try {
            await navigator.clipboard.writeText(url);
            copied = true;
        } catch {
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
        this.toast(copied ? `Copied link: ${item.name}` : 'Could not copy link', copied ? 'info' : 'error');
    }

    toast(message, type = 'info') {
        const el = $('#toast');
        el.textContent = message;
        el.className = `toast show ${type}`;
        clearTimeout(this.toastTimer);
        this.toastTimer = setTimeout(() => el.classList.remove('show'), 3500);
    }

    announce(message) {
        const sr = $('#srStatus');
        sr.textContent = '';
        requestAnimationFrame(() => { sr.textContent = message; });
    }

    loadTheme() {
        const saved = localStorage.getItem('wgs-theme');
        const prefersLight = window.matchMedia('(prefers-color-scheme: light)').matches;
        const isLight = saved ? saved === 'light' : prefersLight;
        this.applyTheme(isLight);
    }

    toggleTheme() {
        const isLight = !document.documentElement.classList.contains('light');
        localStorage.setItem('wgs-theme', isLight ? 'light' : 'dark');
        this.applyTheme(isLight);
    }

    applyTheme(isLight) {
        document.documentElement.classList.toggle('light', isLight);
        const btn = $('#themeToggle');
        btn.replaceChildren(svgIcon(isLight ? 'moon' : 'sun', 16));
        btn.setAttribute('aria-label', isLight ? 'Switch to dark theme' : 'Switch to light theme');
        const meta = $('#themeColorMeta');
        if (meta) meta.setAttribute('content', isLight ? '#FAFAFA' : '#0E0E10');
    }
}

new SwissApp();
