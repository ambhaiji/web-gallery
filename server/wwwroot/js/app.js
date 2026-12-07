import { WsClient } from './ws.js';
import { VirtualGrid } from './grid.js';
import { Lightbox } from './lightbox.js';
import {
    mediaUrl, thumbUrl, metaUrl, debounce,
    formatSize, formatDuration, formatDate, plural, extOf, sortEntries, svgIcon,
} from './util.js';

const $ = (sel) => document.querySelector(sel);

const KIND_LABELS = { dir: 'Folder', audio: 'Audio', video: 'Video', image: 'Image' };
const FILTER_DEFS = [
    { key: 'all', label: 'All items', icon: 'grid' },
    { key: 'image', label: 'Images', icon: 'image' },
    { key: 'video', label: 'Videos', icon: 'video' },
    { key: 'audio', label: 'Audio', icon: 'audio' },
    { key: 'dir', label: 'Folders', icon: 'folder' },
];

const finePointer = () => window.matchMedia('(hover: hover) and (pointer: fine)').matches;

class App {
    constructor() {
        this.entries = [];
        this.path = '';
        this.parent = '';
        this.query = '';
        this.kindFilter = 'all';
        this.sort = localStorage.getItem('wg-sort') || 'name-asc';
        this.view = localStorage.getItem('wg-view') || 'grid';
        this.density = localStorage.getItem('wg-density') || 'comfortable';
        this.durations = new Map();
        this.deferredInstall = null;
        this.tooltipTimer = null;
        this.tooltipItem = null;
        this.tooltipEl = null;

        this.mountStaticIcons();

        this.ws = new WsClient({ onStatus: (up) => this.onConnection(up) });
        this.lightbox = new Lightbox($('#lightbox'), {
            onCopy: (item) => this.copyLink(item),
            getDuration: (item, cb) => this.withDuration(item, cb),
            announce: (msg) => this.announce(msg),
            onClose: ({ fromHistory, item }) => {
                if (!fromHistory && history.state?.lb) {
                    history.back();
                }
                if (item) {
                    const idx = this.visible.indexOf(item);
                    if (idx >= 0) this.grid.focusIndex(idx);
                }
            },
        });

        this.grid = new VirtualGrid($('#gridScroller'), {
            view: this.view,
            density: this.density,
            aspectRatio: 0.74,
            footerHeight: 54,
            listRowHeight: 62,
            gap: 12,
            renderCell: (item, el, idx, ctx) => this.renderCell(item, el, idx, ctx),
        });

        this.syncDisplayControls();
        this.loadTheme();
        this.bind();
        this.registerPwa();
    }

    mountStaticIcons() {
        $('#menuBtn').appendChild(svgIcon('menu', 20));
        $('#closeSidebarBtn').appendChild(svgIcon('close', 20));
        $('#upBtn').appendChild(svgIcon('up', 18));
        $('#editPathBtn').appendChild(svgIcon('path', 16));
        $('#cancelPathBtn').appendChild(svgIcon('close', 16));
        $('#searchIconSlot').appendChild(svgIcon('search', 16));
        $('#installBtn').appendChild(svgIcon('install', 18));
        $('#emptyIconSlot').appendChild(svgIcon('folder', 44));

        // Lightbox buttons
        $('.lb-info-btn').appendChild(svgIcon('info', 19));
        $('.lb-download').appendChild(svgIcon('download', 19));
        $('.lb-share').appendChild(svgIcon('share', 18));
        $('.lb-copy').appendChild(svgIcon('link', 18));
        $('.lb-close').appendChild(svgIcon('close', 20));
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

        $('#searchInput').addEventListener('input', debounce((e) => {
            this.query = e.target.value.trim().toLowerCase();
            this.refresh();
        }, 140));

        const sortEl = $('#sortSelect');
        sortEl.value = this.sort;
        sortEl.addEventListener('change', (e) => {
            this.sort = e.target.value;
            localStorage.setItem('wg-sort', this.sort);
            this.refresh();
        });

        for (const btn of document.querySelectorAll('[data-view]')) {
            btn.addEventListener('click', () => this.setView(btn.dataset.view));
        }
        $('#mobileViewBtn').addEventListener('click', () => {
            this.setView(this.view === 'grid' ? 'list' : 'grid');
        });
        for (const btn of document.querySelectorAll('[data-density]')) {
            btn.addEventListener('click', () => this.setDensity(btn.dataset.density));
        }

        $('#themeToggle').addEventListener('click', () => this.toggleTheme());
        $('#menuBtn').addEventListener('click', () => this.toggleSidebar(true));
        $('#closeSidebarBtn').addEventListener('click', () => this.toggleSidebar(false));
        $('#sidebarBackdrop').addEventListener('click', () => this.toggleSidebar(false));
        $('#emptyState .empty-action').addEventListener('click', () => this.resetFilters());

        $('#gridScroller').addEventListener('scroll', () => this.hideTooltip(), { passive: true });
        $('#tooltip').addEventListener('mouseenter', () => clearTimeout(this.tooltipTimer));
        $('#tooltip').addEventListener('mouseleave', () => this.scheduleHideTooltip());

        // Global keyboard shortcuts
        document.addEventListener('keydown', (e) => {
            if (this.lightbox.isOpen()) return;
            const inInput = /^(INPUT|SELECT|TEXTAREA)$/.test(document.activeElement?.tagName || '');
            if (e.key === 'Escape') {
                this.hideTooltip();
                this.toggleSidebar(false);
                if (!$('#pathForm').classList.contains('hidden')) this.closePathEditor();
                return;
            }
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
            } else if (e.altKey && e.key === 'ArrowUp' && this.parent) {
                e.preventDefault();
                this.navigate(this.parent);
            }
        });

        // Browser / mobile Back button support
        window.addEventListener('popstate', (e) => {
            if (this.lightbox.isOpen()) {
                this.lightbox.close({ fromHistory: true });
                return;
            }
            const targetPath = e.state?.path || new URLSearchParams(location.search).get('path');
            if (targetPath && targetPath !== this.path) {
                this.navigate(targetPath, { pushHistory: false });
            }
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
    }

    toggleSidebar(open) {
        const sb = $('#sidebar');
        const bd = $('#sidebarBackdrop');
        sb.classList.toggle('open', open);
        bd.classList.toggle('hidden', !open);
        $('#menuBtn').setAttribute('aria-expanded', String(open));
    }

    setView(view) {
        this.view = view;
        localStorage.setItem('wg-view', view);
        this.syncDisplayControls();
        this.grid.setOptions({ view });
        this.announce(`Switched to ${view} view`);
    }

    setDensity(density) {
        this.density = density;
        localStorage.setItem('wg-density', density);
        this.syncDisplayControls();
        this.grid.setOptions({ density });
    }

    syncDisplayControls() {
        for (const btn of document.querySelectorAll('[data-view]')) {
            btn.setAttribute('aria-pressed', String(btn.dataset.view === this.view));
        }
        for (const btn of document.querySelectorAll('[data-density]')) {
            btn.setAttribute('aria-pressed', String(btn.dataset.density === this.density));
            btn.disabled = this.view === 'list';
        }
        const mv = $('#mobileViewBtn');
        mv.replaceChildren(svgIcon(this.view === 'grid' ? 'list' : 'grid', 18));
        mv.setAttribute('aria-label', this.view === 'grid' ? 'Switch to list view' : 'Switch to grid view');
    }

    async onConnection(up) {
        $('#connBanner').classList.toggle('hidden', up);
        if (!up) return;
        try {
            const res = await this.ws.request('drives');
            this.renderOrigins(res.entries, res.fullAccess);
            const urlPath = new URLSearchParams(location.search).get('path');
            if (!this.path && urlPath) {
                this.navigate(urlPath, { pushHistory: false });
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
            btn.className = 'origin-btn';
            btn.dataset.path = o.path;
            btn.append(svgIcon('drive', 16), Object.assign(document.createElement('span'), { textContent: o.name }));
            btn.addEventListener('click', () => {
                this.toggleSidebar(false);
                this.navigate(o.path);
            });
            box.appendChild(btn);
        }
        const badge = $('#modeBadge');
        badge.hidden = false;
        badge.textContent = fullAccess ? 'All drives' : 'Scoped';
        badge.className = `mode-badge ${fullAccess ? 'full' : 'restricted'}`;
    }

    markActiveOrigin() {
        for (const btn of document.querySelectorAll('.origin-btn')) {
            const p = btn.dataset.path;
            const active = this.path.toLowerCase().startsWith(p.toLowerCase());
            btn.classList.toggle('active', active);
            btn.setAttribute('aria-current', active ? 'location' : 'false');
        }
    }

    async navigate(path, { pushHistory = true } = {}) {
        if (!path || !path.trim()) return;
        const loadingTimer = setTimeout(() => $('#skeleton').classList.remove('hidden'), 120);
        try {
            const res = await this.ws.request('list', { path: path.trim() });
            const changedFolder = res.path !== this.path;
            this.path = res.path;
            this.parent = res.parent;
            this.entries = res.entries;
            if (changedFolder) {
                this.kindFilter = 'all';
            }
            $('#pathInput').value = res.path;
            $('#upBtn').disabled = !res.parent;
            this.renderBreadcrumbs(res.path);
            this.markActiveOrigin();
            this.refresh();

            const nextUrl = `?path=${encodeURIComponent(res.path)}`;
            if (pushHistory) history.pushState({ path: res.path }, '', nextUrl);
            else history.replaceState({ path: res.path }, '', nextUrl);

            this.announce(`Opened ${res.path}, ${plural(res.entries.length, 'item')}`);
        } catch (err) {
            this.toast(err.message, 'error');
        } finally {
            clearTimeout(loadingTimer);
            $('#skeleton').classList.add('hidden');
        }
    }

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
            const li = document.createElement('li');
            li.className = 'crumb-item';
            const isLast = i === shown.length - 1;
            if (seg.target) {
                const btn = document.createElement('button');
                btn.type = 'button';
                btn.className = `crumb${isLast ? ' current' : ''}`;
                btn.textContent = seg.label;
                if (isLast) btn.setAttribute('aria-current', 'page');
                btn.addEventListener('click', () => this.navigate(seg.target));
                li.appendChild(btn);
            } else {
                li.appendChild(Object.assign(document.createElement('span'),
                    { className: 'crumb-ellipsis', textContent: '…', 'aria-hidden': 'true' }));
            }
            if (!isLast) {
                const sep = document.createElement('span');
                sep.className = 'crumb-sep';
                sep.textContent = '/';
                sep.setAttribute('aria-hidden', 'true');
                li.appendChild(sep);
            }
            box.appendChild(li);
        });
        const wrap = $('#breadcrumbsWrap');
        if (wrap) requestAnimationFrame(() => { wrap.scrollLeft = wrap.scrollWidth; });
    }

    get visible() {
        let list = this.entries;
        if (this.kindFilter !== 'all') {
            list = list.filter((e) => e.kind === this.kindFilter);
        }
        if (this.query) {
            list = list.filter((e) => e.name.toLowerCase().includes(this.query));
        }
        return sortEntries(list, this.sort);
    }

    refresh() {
        const items = this.visible;
        this.renderTypeFilters();
        this.grid.setItems(items);
        this.renderStats(items);
        this.renderEmptyState(items);
        this.hideTooltip();
    }

    renderTypeFilters() {
        const counts = { all: this.entries.length, image: 0, video: 0, audio: 0, dir: 0 };
        for (const e of this.entries) {
            if (counts[e.kind] !== undefined) counts[e.kind]++;
        }

        const railBox = $('#typeFilters');
        const mobileBox = $('#mobileFilters');
        railBox.replaceChildren();
        mobileBox.replaceChildren();

        for (const f of FILTER_DEFS) {
            if (f.key !== 'all' && counts[f.key] === 0 && this.kindFilter !== f.key) continue;
            const active = this.kindFilter === f.key;

            const railBtn = document.createElement('button');
            railBtn.type = 'button';
            railBtn.className = `filter-btn${active ? ' active' : ''}`;
            railBtn.setAttribute('aria-pressed', String(active));
            railBtn.append(
                svgIcon(f.icon, 16),
                Object.assign(document.createElement('span'), { className: 'filter-name', textContent: f.label }),
                Object.assign(document.createElement('span'), { className: 'filter-count', textContent: String(counts[f.key]) }),
            );
            railBtn.addEventListener('click', () => {
                this.kindFilter = f.key;
                this.toggleSidebar(false);
                this.refresh();
                this.announce(`Showing ${f.label.toLowerCase()}, ${plural(this.visible.length, 'item')}`);
            });
            railBox.appendChild(railBtn);

            const chip = document.createElement('button');
            chip.type = 'button';
            chip.className = `chip${active ? ' active' : ''}`;
            chip.setAttribute('aria-pressed', String(active));
            chip.textContent = `${f.key === 'all' ? 'All' : f.label} (${counts[f.key]})`;
            chip.addEventListener('click', () => {
                this.kindFilter = f.key;
                this.refresh();
            });
            mobileBox.appendChild(chip);
        }
    }

    renderStats(items) {
        const dirs = items.filter((e) => e.dir).length;
        const files = items.length - dirs;
        const size = items.reduce((sum, e) => sum + (e.dir ? 0 : e.size), 0);
        const parts = [];
        if (dirs) parts.push(plural(dirs, 'folder'));
        if (files) parts.push(plural(files, 'file'));
        if (size) parts.push(formatSize(size));
        $('#stats').textContent = parts.join('  /  ') || 'Empty folder';
    }

    renderEmptyState(items) {
        const box = $('#emptyState');
        if (items.length) {
            box.classList.add('hidden');
            return;
        }
        box.classList.remove('hidden');
        const hasFilter = Boolean(this.query) || this.kindFilter !== 'all';
        if (hasFilter) {
            box.querySelector('.empty-title').textContent = 'No matching media';
            box.querySelector('.empty-desc').textContent = this.query
                ? `Nothing in this folder matched “${this.query}”.`
                : 'No items match the selected media filter.';
            box.querySelector('.empty-action').classList.remove('hidden');
        } else {
            box.querySelector('.empty-title').textContent = 'No media in this folder';
            box.querySelector('.empty-desc').textContent = 'Open a subfolder or choose another drive location to browse.';
            box.querySelector('.empty-action').classList.add('hidden');
        }
    }

    resetFilters() {
        $('#searchInput').value = '';
        this.query = '';
        this.kindFilter = 'all';
        this.refresh();
    }

    metaParts(item, duration) {
        const parts = [];
        parts.push(item.dir ? 'Folder' : extOf(item.name) || KIND_LABELS[item.kind]);
        if (!item.dir && item.size) parts.push(formatSize(item.size));
        if (duration) parts.push(formatDuration(duration));
        return parts;
    }

    renderCell(item, el, index, { view, isActive, thumbSize }) {
        el.classList.add(item.dir ? 'cell-dir' : `cell-${item.kind}`);

        // Primary interactive control (sibling to copy button — zero nested interactive elements!)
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
            img.alt = '';
            img.src = thumbUrl(item.path, thumbSize);
            img.onload = () => img.classList.add('loaded');
            img.onerror = () => img.replaceWith(this.iconBox(item));
            mediaBox.appendChild(img);
        } else {
            mediaBox.appendChild(this.iconBox(item));
        }

        const cachedDur = (!item.dir && (item.kind === 'video' || item.kind === 'audio'))
            ? (typeof this.durations.get(item.path) === 'number' ? this.durations.get(item.path) : null)
            : null;

        // Video/Audio badge overlaid cleanly on the frame (grid mode)
        let durBadge = null;
        if (view === 'grid' && !item.dir && (item.kind === 'video' || item.kind === 'audio')) {
            durBadge = document.createElement('span');
            durBadge.className = 'media-badge';
            durBadge.setAttribute('aria-hidden', 'true');
            durBadge.append(
                svgIcon(item.kind === 'video' ? 'play' : 'audio', 11),
                Object.assign(document.createElement('span'), {
                    className: 'media-badge-text',
                    textContent: cachedDur ? formatDuration(cachedDur) : (item.kind === 'video' ? 'Video' : 'Audio'),
                }),
            );
            mediaBox.appendChild(durBadge);
        }

        const info = document.createElement('div');
        info.className = 'cell-info';
        const name = Object.assign(document.createElement('span'), {
            className: 'cell-name',
            textContent: item.name,
        });
        const meta = Object.assign(document.createElement('span'), {
            className: 'cell-meta',
            textContent: this.metaParts(item, cachedDur).join('  '),
        });
        info.append(name, meta);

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
                    history.pushState({ path: this.path, lb: true }, '');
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
            copy.appendChild(svgIcon('link', 15));
            copy.addEventListener('click', (e) => {
                e.stopPropagation();
                this.copyLink(item);
            });
            el.appendChild(copy);
        }

        if (!item.dir && (item.kind === 'video' || item.kind === 'audio') && cachedDur === null) {
            this.withDuration(item, (d) => {
                if (!d) return;
                meta.textContent = this.metaParts(item, d).join('  ');
                if (durBadge) {
                    const txt = durBadge.querySelector('.media-badge-text');
                    if (txt) txt.textContent = formatDuration(d);
                }
            });
        }

        // Hover tooltip strictly on fine-pointer desktop devices (WCAG 1.4.13 compliant)
        el.addEventListener('mouseenter', () => {
            if (!finePointer()) return;
            clearTimeout(this.tooltipTimer);
            this.tooltipTimer = setTimeout(() => this.showTooltip(el, item), 320);
        });
        el.addEventListener('mouseleave', () => this.scheduleHideTooltip());
    }

    iconBox(item) {
        const box = document.createElement('div');
        box.className = `cell-icon kind-${item.kind}`;
        box.appendChild(svgIcon(item.kind === 'dir' ? 'folder' : item.kind, 34));
        return box;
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
        this.tooltipEl = el;
        this.tooltipItem = item;
        const tip = $('#tooltip');
        const rows = [
            ['Name', item.name],
            ['Type', item.dir ? 'Folder' : `${KIND_LABELS[item.kind]} (${extOf(item.name)})`],
        ];
        if (!item.dir) rows.push(['Size', formatSize(item.size) || '0 B']);
        const duration = this.durations.get(item.path);
        if (typeof duration === 'number') rows.push(['Duration', formatDuration(duration)]);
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
        this.toast(copied ? `Copied link for ${item.name}` : 'Could not copy link', copied ? 'info' : 'error');
    }

    toast(message, type = 'info') {
        const el = $('#toast');
        el.textContent = message;
        el.className = `toast show ${type}`;
        clearTimeout(this.toastTimer);
        this.toastTimer = setTimeout(() => el.classList.remove('show'), 3600);
    }

    announce(message) {
        const sr = $('#srStatus');
        sr.textContent = '';
        requestAnimationFrame(() => { sr.textContent = message; });
    }

    loadTheme() {
        const saved = localStorage.getItem('wg-theme');
        const prefersLight = window.matchMedia('(prefers-color-scheme: light)').matches;
        const isLight = saved ? saved === 'light' : false; // Darkroom defaults to dark
        document.body.classList.toggle('light', isLight);
        this.syncThemeChrome(isLight);
    }

    toggleTheme() {
        const isLight = document.body.classList.toggle('light');
        localStorage.setItem('wg-theme', isLight ? 'light' : 'dark');
        this.syncThemeChrome(isLight);
    }

    syncThemeChrome(isLight) {
        const btn = $('#themeToggle');
        btn.replaceChildren(svgIcon(isLight ? 'moon' : 'sun', 18));
        btn.setAttribute('aria-label', isLight ? 'Switch to darkroom theme' : 'Switch to contact paper light theme');
        const meta = $('#themeColorMeta');
        if (meta) meta.setAttribute('content', isLight ? '#F6F5F1' : '#111214');
    }
}

new App();
