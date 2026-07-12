// Windowed virtual grid: uniform cells, only viewport ± buffer rows exist in the DOM.
// Departing cells are removed outright, releasing their decoded thumbnails; the browser
// HTTP cache (plus the server) makes scroll-back re-fetch cheap. No object URLs anywhere.
export class VirtualGrid {
    constructor(scroller, { minCellWidth = 200, cellHeight = 210, gap = 12, bufferRows = 2, renderCell }) {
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

        this.scheduled = false;
        scroller.addEventListener('scroll', () => this.schedule());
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

    layout() {
        const width = this.scroller.clientWidth - this.gap;
        this.cols = Math.max(1, Math.floor(width / (this.minCellWidth + this.gap)));
        this.cellWidth = Math.floor(width / this.cols) - this.gap;
        const rows = Math.ceil(this.items.length / this.cols);
        this.spacer.style.height = `${rows * (this.cellHeight + this.gap) + this.gap}px`;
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
        const rowStride = this.cellHeight + this.gap;
        const firstRow = Math.max(0, Math.floor(this.scroller.scrollTop / rowStride) - this.bufferRows);
        const lastRow = Math.floor((this.scroller.scrollTop + this.scroller.clientHeight) / rowStride) + this.bufferRows;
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
            el.style.width = `${this.cellWidth}px`;
            el.style.height = `${this.cellHeight}px`;
            el.style.transform = `translate(${this.gap + (i % this.cols) * (this.cellWidth + this.gap)}px, ` +
                `${this.gap + Math.floor(i / this.cols) * rowStride}px)`;
            this.renderCell(this.items[i], el, i);
            this.spacer.appendChild(el);
            this.mounted.set(i, el);
        }
    }
}
