// Windowed virtual grid & list: uniform cells, responsive mobile column counts,
// roving tabindex for WCAG keyboard navigation, and zero nested interactive controls.
export class VirtualGrid {
    constructor(scroller, {
        view = 'grid',
        density = 'comfortable',
        aspectRatio = 0.78,
        footerHeight = 56,
        listRowHeight = 62,
        gap = 12,
        bufferRows = 2,
        renderCell,
        onUnmountCell,
    }) {
        this.scroller = scroller;
        this.view = view;
        this.density = density;
        this.aspectRatio = aspectRatio;
        this.footerHeight = footerHeight;
        this.listRowHeight = listRowHeight;
        this.gap = gap;
        this.bufferRows = bufferRows;
        this.renderCell = renderCell;
        this.onUnmountCell = onUnmountCell;

        this.items = [];
        this.mounted = new Map();
        this.activeIndex = 0;
        this.lastWidth = 0;
        this.paused = false;

        this.spacer = document.createElement('div');
        this.spacer.className = 'grid-spacer';
        this.spacer.setAttribute('role', 'list');
        scroller.appendChild(this.spacer);

        this.endNote = document.createElement('div');
        this.endNote.className = 'grid-end';
        this.endNote.textContent = 'End of folder';
        this.spacer.appendChild(this.endNote);

        this.scheduled = false;
        scroller.addEventListener('scroll', () => this.schedule(), { passive: true });
        scroller.addEventListener('keydown', (e) => this.onKey(e));

        this.resizeRaf = 0;
        this.ro = new ResizeObserver(() => {
            const w = this.scroller.clientWidth;
            if (w && w !== this.lastWidth) {
                cancelAnimationFrame(this.resizeRaf);
                this.resizeRaf = requestAnimationFrame(() => this.layout());
            }
        });
        this.ro.observe(scroller);
        this.layout();
    }

    setOptions({ view, density, gap, aspectRatio, footerHeight, listRowHeight }) {
        if (view !== undefined) this.view = view;
        if (density !== undefined) this.density = density;
        if (gap !== undefined) this.gap = gap;
        if (aspectRatio !== undefined) this.aspectRatio = aspectRatio;
        if (footerHeight !== undefined) this.footerHeight = footerHeight;
        if (listRowHeight !== undefined) this.listRowHeight = listRowHeight;
        this.layout();
    }

    unmountElement(index, el) {
        const img = el.querySelector('img.thumb');
        if (img && !img.complete) {
            // Abort in-flight browser fetch so scrolled-past thumbnails never block viewport or playback
            img.onload = null;
            img.onerror = null;
            img.src = '';
            img.removeAttribute('src');
        }
        const item = this.items[index];
        if (item) this.onUnmountCell?.(item, el, index);
        el.remove();
    }

    clearMounted() {
        for (const [index, el] of this.mounted) this.unmountElement(index, el);
        this.mounted.clear();
    }

    pauseMediaLoading() {
        this.paused = true;
        for (const el of this.mounted.values()) {
            const img = el.querySelector('img.thumb');
            if (img && !img.complete && img.getAttribute('src')) {
                img.dataset.deferredSrc = img.getAttribute('src');
                img.onload = null;
                img.onerror = null;
                img.src = '';
                img.removeAttribute('src');
            }
        }
    }

    resumeMediaLoading() {
        this.paused = false;
        for (const el of this.mounted.values()) {
            const img = el.querySelector('img.thumb');
            if (img && img.dataset.deferredSrc) {
                const src = img.dataset.deferredSrc;
                delete img.dataset.deferredSrc;
                img.onload = () => img.classList.add('loaded');
                img.src = src;
            }
        }
    }

    setItems(items) {
        this.items = items;
        this.activeIndex = 0;
        this.clearMounted();
        this.scroller.scrollTop = 0;
        this.layout();
    }

    get rowStride() { return this.cellHeight + this.effectiveGap; }

    computeGeometry(viewportWidth) {
        const isMobile = viewportWidth < 640;
        if (this.view === 'list') {
            this.effectiveGap = isMobile ? 6 : 8;
            const pad = isMobile ? 10 : 16;
            this.padX = pad;
            this.cols = 1;
            this.cellWidth = Math.max(160, viewportWidth - pad * 2);
            this.cellHeight = isMobile ? Math.max(68, this.listRowHeight) : this.listRowHeight;
            return;
        }

        this.effectiveGap = isMobile ? Math.min(this.gap, 8) : this.gap;
        this.padX = isMobile ? 10 : 16;
        const inner = Math.max(180, viewportWidth - this.padX * 2);

        if (isMobile) {
            const mobileCols = this.density === 'compact' ? 3 : this.density === 'large' ? 1 : 2;
            this.cols = mobileCols;
        } else {
            const minW = this.density === 'compact' ? 164 : this.density === 'large' ? 290 : 216;
            this.cols = Math.max(2, Math.floor((inner + this.effectiveGap) / (minW + this.effectiveGap)));
        }

        this.cellWidth = Math.floor((inner - this.effectiveGap * (this.cols - 1)) / this.cols);
        const mediaH = Math.round(this.cellWidth * this.aspectRatio);
        const footerH = this.density === 'compact' && isMobile ? Math.max(40, this.footerHeight - 12) : this.footerHeight;
        this.cellHeight = mediaH + footerH;
    }

    layout() {
        const width = this.scroller.clientWidth;
        if (!width) return;
        this.lastWidth = width;
        this.computeGeometry(width);

        this.scroller.dataset.view = this.view;
        this.scroller.dataset.density = this.density;

        const rows = Math.ceil(this.items.length / this.cols);
        const topPad = this.effectiveGap;
        const contentBottom = topPad + rows * this.rowStride;

        this.endNote.hidden = this.items.length === 0;
        this.endNote.style.top = `${contentBottom}px`;
        this.spacer.style.height = `${contentBottom + (this.items.length ? 56 : 0)}px`;

        this.clearMounted();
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
        if (!this.items.length || !this.cols) return;
        const firstRow = Math.max(0, Math.floor(this.scroller.scrollTop / this.rowStride) - this.bufferRows);
        const lastRow = Math.floor((this.scroller.scrollTop + this.scroller.clientHeight) / this.rowStride) + this.bufferRows;
        const first = firstRow * this.cols;
        const last = Math.min(this.items.length - 1, (lastRow + 1) * this.cols - 1);

        for (const [index, el] of this.mounted) {
            if (index < first || index > last) {
                this.unmountElement(index, el);
                this.mounted.delete(index);
            }
        }

        const topPad = this.effectiveGap;
        for (let i = first; i <= last; i++) {
            if (this.mounted.has(i)) continue;
            const el = document.createElement('div');
            el.className = `cell cell-${this.view}`;
            el.setAttribute('role', 'listitem');
            el.dataset.index = String(i);
            el.style.width = `${this.cellWidth}px`;
            el.style.height = `${this.cellHeight}px`;
            const col = i % this.cols;
            const row = Math.floor(i / this.cols);
            const x = this.padX + col * (this.cellWidth + this.effectiveGap);
            const y = topPad + row * this.rowStride;
            el.style.transform = `translate3d(${x}px, ${y}px, 0)`;

            this.renderCell(this.items[i], el, i, {
                view: this.view,
                density: this.density,
                isActive: i === this.activeIndex,
                thumbSize: this.cellWidth > 260 ? 512 : 320,
            });
            this.spacer.appendChild(el);
            this.mounted.set(i, el);
        }
    }

    updateRovingTabindex(newIndex) {
        const prev = this.mounted.get(this.activeIndex)?.querySelector('.cell-open');
        if (prev) prev.tabIndex = -1;
        this.activeIndex = Math.max(0, Math.min(this.items.length - 1, newIndex));
        const curr = this.mounted.get(this.activeIndex)?.querySelector('.cell-open');
        if (curr) curr.tabIndex = 0;
    }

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
            default: return;
        }
        e.preventDefault();
        this.focusIndex(Math.max(0, Math.min(this.items.length - 1, target)));
    }

    focusIndex(i) {
        if (i < 0 || i >= this.items.length) return;
        this.updateRovingTabindex(i);
        const top = this.effectiveGap + Math.floor(i / this.cols) * this.rowStride;
        const viewTop = this.scroller.scrollTop;
        const viewBottom = viewTop + this.scroller.clientHeight;
        if (top < viewTop) this.scroller.scrollTop = Math.max(0, top - this.effectiveGap);
        else if (top + this.cellHeight > viewBottom) {
            this.scroller.scrollTop = top + this.cellHeight + this.effectiveGap - this.scroller.clientHeight;
        }
        this.render();
        const btn = this.mounted.get(i)?.querySelector('.cell-open');
        if (btn) {
            btn.tabIndex = 0;
            btn.focus({ preventScroll: true });
        }
    }
}
