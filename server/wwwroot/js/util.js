export const mediaUrl = (path) => `/api/media?path=${encodeURIComponent(path)}`;
export const thumbUrl = (path, size = 320) => `/api/thumb?path=${encodeURIComponent(path)}&size=${size}`;
export const metaUrl = (path) => `/api/meta?path=${encodeURIComponent(path)}`;

export function debounce(fn, ms) {
    let timer;
    return (...args) => {
        clearTimeout(timer);
        timer = setTimeout(() => fn(...args), ms);
    };
}

export function formatSize(bytes) {
    if (!bytes) return '';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.min(units.length - 1, Math.floor(Math.log2(bytes) / 10));
    return `${(bytes / 2 ** (10 * i)).toFixed(i ? 1 : 0)} ${units[i]}`;
}

export function formatDuration(seconds) {
    if (seconds == null || !isFinite(seconds) || seconds <= 0) return '';
    const s = Math.round(seconds);
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const ss = String(s % 60).padStart(2, '0');
    return h ? `${h}:${String(m).padStart(2, '0')}:${ss}` : `${m}:${ss}`;
}

const dateFmt = new Intl.DateTimeFormat(undefined, {
    year: 'numeric', month: 'short', day: 'numeric',
    hour: '2-digit', minute: '2-digit',
});

export function formatDate(iso) {
    if (!iso) return '';
    const d = new Date(iso);
    return isNaN(d.getTime()) ? '' : dateFmt.format(d);
}

export const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;

export const extOf = (name) => {
    const i = name.lastIndexOf('.');
    return i > 0 ? name.slice(i + 1).toUpperCase() : '';
};

const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

export function sortEntries(entries, mode) {
    const dirsFirst = (a, b) => Number(b.dir) - Number(a.dir);
    const by = {
        'name-asc': (a, b) => dirsFirst(a, b) || collator.compare(a.name, b.name),
        'name-desc': (a, b) => dirsFirst(a, b) || collator.compare(b.name, a.name),
        'size-asc': (a, b) => dirsFirst(a, b) || a.size - b.size,
        'size-desc': (a, b) => dirsFirst(a, b) || b.size - a.size,
        'date-asc': (a, b) => dirsFirst(a, b) || a.mtime.localeCompare(b.mtime),
        'date-desc': (a, b) => dirsFirst(a, b) || b.mtime.localeCompare(a.mtime),
    }[mode] ?? (() => 0);
    return [...entries].sort(by);
}

const ICONS = {
    folder: '<path d="M3 7a2 2 0 0 1 2-2h4.2l2 2H19a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7z"/>',
    image: '<rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="8.5" cy="9.5" r="1.5"/><path d="M21 15l-5-5L5 20"/>',
    video: '<rect x="2.5" y="5" width="14" height="14" rx="2"/><path d="M16.5 10l5-3v10l-5-3z"/>',
    audio: '<path d="M9 18V6l11-2v12"/><circle cx="6.5" cy="18" r="2.5"/><circle cx="17.5" cy="16" r="2.5"/>',
    play: '<polygon points="6,4 20,12 6,20" fill="currentColor" stroke="none"/>',
    drive: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M3 13h18"/><circle cx="7.5" cy="16" r="1" fill="currentColor" stroke="none"/>',
    up: '<path d="M12 19V5"/><path d="M6 11l6-6 6 6"/>',
    search: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-3.5-3.5"/>',
    copy: '<rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
    link: '<path d="M10 13a5 5 0 0 0 7.07 0l2.12-2.12a5 5 0 0 0-7.07-7.07L10.7 5.22"/><path d="M14 11a5 5 0 0 0-7.07 0L4.81 13.1a5 5 0 0 0 7.07 7.07l1.41-1.41"/>',
    sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41"/>',
    moon: '<path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/>',
    grid: '<rect x="3" y="3" width="7" height="7" rx="1"/><rect x="14" y="3" width="7" height="7" rx="1"/><rect x="3" y="14" width="7" height="7" rx="1"/><rect x="14" y="14" width="7" height="7" rx="1"/>',
    list: '<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>',
    close: '<path d="M18 6L6 18M6 6l12 12"/>',
    prev: '<path d="M15 18l-6-6 6-6"/>',
    next: '<path d="M9 18l6-6-6-6"/>',
    info: '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4M12 8h.01"/>',
    download: '<path d="M12 3v12"/><path d="M7 10l5 5 5-5"/><path d="M4 20h16"/>',
    share: '<circle cx="18" cy="5" r="3"/><circle cx="6" cy="12" r="3"/><circle cx="18" cy="19" r="3"/><path d="M8.6 13.5l6.8 4M15.4 6.5l-6.8 4"/>',
    menu: '<path d="M4 7h16M4 12h16M4 17h16"/>',
    install: '<rect x="4" y="3" width="16" height="18" rx="2"/><path d="M12 7v7"/><path d="M9 11l3 3 3-3"/>',
    path: '<path d="M4 17l6-5-6-5"/><path d="M12 19h8"/>',
    zoomIn: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-3.5-3.5M11 8v6M8 11h6"/>',
    zoomOut: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-3.5-3.5M8 11h6"/>',
    filter: '<path d="M3 5h18l-7 8v5l-4 2v-7L3 5z"/>',
    flatten: '<polygon points="12 2 2 7 12 12 22 7 12 2"/><polyline points="2 12 12 17 22 12"/><polyline points="2 17 12 22 22 17"/>',
    check: '<path d="M20 6L9 17l-5-5"/>',
};

export function svgIcon(name, size = 18) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('width', String(size));
    svg.setAttribute('height', String(size));
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '1.8');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    svg.setAttribute('aria-hidden', 'true');
    svg.setAttribute('focusable', 'false');
    svg.innerHTML = ICONS[name] || ICONS.image;
    return svg;
}

/**
 * Enables desktop horizontal wheel scrolling and mouse-down drag-to-scroll (behaving like touch)
 * on horizontally overflowing strips (breadcrumbs, tabs), without hijacking normal button clicks.
 */
export function enableDragScroll(el) {
    if (!el) return { update() {} };

    let isDown = false;
    let dragged = false;
    let suppressClick = false;
    let startX = 0;
    let startScrollLeft = 0;

    const update = () => {
        const max = el.scrollWidth - el.clientWidth;
        const scrollable = max > 2;
        el.classList.toggle('is-scrollable', scrollable);
        el.classList.toggle('can-scroll-left', scrollable && el.scrollLeft > 2);
        el.classList.toggle('can-scroll-right', scrollable && el.scrollLeft < max - 2);
    };

    el.addEventListener('wheel', (e) => {
        if (el.scrollWidth <= el.clientWidth) return;
        const delta = Math.abs(e.deltaY) >= Math.abs(e.deltaX) ? e.deltaY : e.deltaX;
        if (!delta) return;
        e.preventDefault();
        el.scrollLeft += delta;
        update();
    }, { passive: false });

    const onMove = (e) => {
        if (!isDown) return;
        const dx = e.clientX - startX;
        if (!dragged && Math.abs(dx) > 5) {
            dragged = true;
            el.classList.add('is-dragging');
        }
        if (dragged) {
            e.preventDefault();
            el.scrollLeft = startScrollLeft - dx;
            update();
        }
    };

    const onUp = () => {
        if (!isDown) return;
        isDown = false;
        window.removeEventListener('mousemove', onMove);
        window.removeEventListener('mouseup', onUp);
        window.removeEventListener('blur', onUp);
        el.classList.remove('is-dragging');
        if (dragged) {
            suppressClick = true;
            setTimeout(() => { suppressClick = false; }, 60);
        }
        dragged = false;
    };

    el.addEventListener('mousedown', (e) => {
        if (e.button !== 0 || el.scrollWidth <= el.clientWidth) return;
        isDown = true;
        dragged = false;
        startX = e.clientX;
        startScrollLeft = el.scrollLeft;
        window.addEventListener('mousemove', onMove);
        window.addEventListener('mouseup', onUp);
        window.addEventListener('blur', onUp);
    });

    el.addEventListener('click', (e) => {
        if (suppressClick) {
            e.preventDefault();
            e.stopPropagation();
            suppressClick = false;
        }
    }, true);

    el.addEventListener('scroll', update, { passive: true });
    let raf = 0;
    new ResizeObserver(() => {
        cancelAnimationFrame(raf);
        raf = requestAnimationFrame(update);
    }).observe(el);

    update();
    return { update };
}
