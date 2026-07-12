export const mediaUrl = (path) => `/api/media?path=${encodeURIComponent(path)}`;
export const thumbUrl = (path, size = 256) => `/api/thumb?path=${encodeURIComponent(path)}&size=${size}`;

export function debounce(fn, ms) {
    let timer;
    return (...args) => {
        clearTimeout(timer);
        timer = setTimeout(() => fn(...args), ms);
    };
}

export function formatSize(bytes) {
    if (bytes === 0) return '';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.min(units.length - 1, Math.floor(Math.log2(bytes) / 10));
    return `${(bytes / 2 ** (10 * i)).toFixed(i ? 1 : 0)} ${units[i]}`;
}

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
    }[mode] ?? ((a, b) => 0);
    return [...entries].sort(by);
}
