// Windowed virtual grid: uniform cells, only viewport ± buffer rows exist in the DOM.
// Departing cells are removed outright, releasing their decoded thumbnails; the browser
// HTTP cache (plus the server) makes scroll-back re-fetch cheap. No object URLs anywhere.
export class VirtualGrid {
    constructor(scroller, { minCellWidth = 200, cellHeight = 234, gap = 12, bufferRows = 2, renderCell }) {
        this.scroller = scroller;
        this.minCellWidth = minCellWidth;
        this.cellHeight = cellHeight;
        this.gap = gap;
        this.bufferRows = bufferRows;
        this.renderCell = renderCell;

        this.items = [];
        this.mounted = new Map(); // index -> element

        this.spacer = document.createElement('div');
        this.spacer.className = 'grid-spacer';
        scroller.appendChild(this.spacer);

        this.endNote = document.createElement('div');
        this.endNote.className = 'grid-end';
        this.endNote.textContent = "— you've reached the end —";
        this.spacer.appendChild(this.endNote);

        this.scheduled = false;
        scroller.addEventListener('scroll', () => this.schedule());
        scroller.addEventListener('keydown', (e) => this.onKey(e));
        new ResizeObserver(() => this.layout()).observe(scroller);
        this.layout();
    }

    setItems(items) {
        this.items = items;
        for (const el of this.mounted.values()) el.remove();
        this.mounted.clear();
        this.scroller.scrollTop = 0;
        this.layout();
    }

    get rowStride() { return this.cellHeight + this.gap; }

    layout() {
        const width = this.scroller.clientWidth - this.gap;
        this.cols = Math.max(1, Math.floor(width / (this.minCellWidth + this.gap)));
        this.cellWidth = Math.floor(width / this.cols) - this.gap;
        const rows = Math.ceil(this.items.length / this.cols);
        const contentBottom = rows * this.rowStride + this.gap;

        this.endNote.hidden = this.items.length === 0;
        this.endNote.style.top = `${contentBottom}px`;
        this.spacer.style.height = `${contentBottom + (this.items.length ? 44 : 0)}px`;

        // Force remount so widths update
        for (const el of this.mounted.values()) el.remove();
        this.mounted.clear();
        this.render();
    }

    schedule() {
        if (this.scheduled) return;
        this.scheduled = true;
        requestAnimationFrame(() => {
            this.scheduled = false;
            this.render();
        });
    }

    render() {
        const firstRow = Math.max(0, Math.floor(this.scroller.scrollTop / this.rowStride) - this.bufferRows);
        const lastRow = Math.floor((this.scroller.scrollTop + this.scroller.clientHeight) / this.rowStride) + this.bufferRows;
        const first = firstRow * this.cols;
        const last = Math.min(this.items.length - 1, (lastRow + 1) * this.cols - 1);

        for (const [index, el] of this.mounted) {
            if (index < first || index > last) {
                el.remove();
                this.mounted.delete(index);
            }
        }

        for (let i = first; i <= last; i++) {
            if (this.mounted.has(i)) continue;
            const el = document.createElement('div');
            el.className = 'cell';
            el.tabIndex = 0;
            el.dataset.index = i;
            el.style.width = `${this.cellWidth}px`;
            el.style.height = `${this.cellHeight}px`;
            el.style.transform = `translate(${this.gap + (i % this.cols) * (this.cellWidth + this.gap)}px, ` +
                `${this.gap + Math.floor(i / this.cols) * this.rowStride}px)`;
            this.renderCell(this.items[i], el, i);
            this.spacer.appendChild(el);
            this.mounted.set(i, el);
        }
    }

    // Keyboard: arrows move between cells (scrolling as needed), Enter/Space activate.
    onKey(e) {
        const cell = e.target.closest?.('.cell');
        if (!cell) return;
        const i = Number(cell.dataset.index);
        let target;
        switch (e.key) {
            case 'ArrowRight': target = i + 1; break;
            case 'ArrowLeft': target = i - 1; break;
            case 'ArrowDown': target = i + this.cols; break;
            case 'ArrowUp': target = i - this.cols; break;
            case 'Home': target = 0; break;
            case 'End': target = this.items.length - 1; break;
            case 'Enter': case ' ':
                e.preventDefault();
                cell.click();
                return;
            default: return;
        }
        e.preventDefault();
        this.focusIndex(Math.max(0, Math.min(this.items.length - 1, target)));
    }

    focusIndex(i) {
        if (i < 0 || i >= this.items.length) return;
        const top = this.gap + Math.floor(i / this.cols) * this.rowStride;
        const viewTop = this.scroller.scrollTop;
        const viewBottom = viewTop + this.scroller.clientHeight;
        if (top < viewTop) this.scroller.scrollTop = top - this.gap;
        else if (top + this.cellHeight > viewBottom) {
            this.scroller.scrollTop = top + this.cellHeight + this.gap - this.scroller.clientHeight;
        }
        this.render(); // mount synchronously so we can focus
        this.mounted.get(i)?.focus();
    }
}
