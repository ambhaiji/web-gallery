import { WsClient } from './ws.js';
import { VirtualGrid } from './grid.js';
import { Lightbox } from './lightbox.js';
import { thumbUrl, debounce, formatSize, sortEntries } from './util.js';

const $ = (sel) => document.querySelector(sel);

const KIND_ICONS = { dir: '📁', audio: '🎵', video: '🎬', image: '🖼️' };

class App {
    constructor() {
        this.entries = [];
        this.path = '';
        this.parent = '';
        this.query = '';
        this.sort = 'name-asc';

        this.ws = new WsClient({ onStatus: (up) => this.onConnection(up) });
        this.lightbox = new Lightbox($('#lightbox'));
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
            btn.textContent = `💾 ${o.name}`;
            btn.addEventListener('click', () => this.navigate(o.path));
            box.appendChild(btn);
        }
        $('#modeBadge').textContent = fullAccess ? 'full access' : 'restricted';
        $('#modeBadge').className = `mode-badge ${fullAccess ? 'full' : 'restricted'}`;
    }

    async navigate(path) {
        if (!path || !path.trim()) return;
        try {
            const res = await this.ws.request('list', { path: path.trim() });
            this.path = res.path;
            this.parent = res.parent;
            this.entries = res.entries;
            $('#pathInput').value = res.path;
            $('#upBtn').disabled = !res.parent;
            this.renderBreadcrumbs(res.path);
            this.refresh();
        } catch (err) {
            this.toast(err.message, 'error');
        }
    }

    renderBreadcrumbs(path) {
        const box = $('#breadcrumbs');
        box.replaceChildren();
        const parts = path.split(/[\\/]/).filter(Boolean);
        let acc = '';
        parts.forEach((part, i) => {
            acc = i === 0 ? `${part}\\` : `${acc}${part}\\`;
            const target = acc;
            const seg = document.createElement('button');
            seg.className = 'crumb';
            seg.textContent = part;
            seg.addEventListener('click', () => this.navigate(target));
            box.appendChild(seg);
            if (i < parts.length - 1) box.appendChild(Object.assign(document.createElement('span'), {
                className: 'crumb-sep', textContent: '›',
            }));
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
        const files = items.filter((e) => !e.dir);
        $('#stats').textContent =
            `${items.filter((e) => e.dir).length} folders · ${files.length} files · ` +
            formatSize(files.reduce((sum, f) => sum + f.size, 0));
    }

    renderCell(item, el) {
        el.classList.add(item.dir ? 'cell-dir' : 'cell-file');

        if (!item.dir && (item.kind === 'image' || item.kind === 'video')) {
            const img = document.createElement('img');
            img.className = 'thumb';
            img.decoding = 'async';
            img.src = thumbUrl(item.path);
            img.onerror = () => img.replaceWith(this.iconFor(item));
            el.appendChild(img);
            if (item.kind === 'video') {
                el.appendChild(Object.assign(document.createElement('span'),
                    { className: 'badge', textContent: '▶' }));
            }
        } else {
            el.appendChild(this.iconFor(item));
        }

        const label = document.createElement('div');
        label.className = 'cell-label';
        label.title = item.name;
        label.textContent = item.name;
        if (!item.dir) {
            label.appendChild(Object.assign(document.createElement('span'),
                { className: 'cell-size', textContent: formatSize(item.size) }));
        }
        el.appendChild(label);

        el.addEventListener('click', () => {
            if (item.dir) {
                this.navigate(item.path);
            } else {
                const files = this.visible.filter((e) => !e.dir);
                this.lightbox.open(files, files.indexOf(item));
            }
        });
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

new App();
