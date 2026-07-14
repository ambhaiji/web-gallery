// Fullscreen viewer with strict media cleanup: on navigate/close the current element is
// paused, its src cleared, and (for video/audio) load() forces the buffer to be released.
import { mediaUrl } from './util.js';

export class Lightbox {
    constructor(root, { onCopy } = {}) {
        this.root = root;
        this.stage = root.querySelector('.lb-stage');
        this.caption = root.querySelector('.lb-caption');
        this.items = [];
        this.index = -1;

        root.querySelector('.lb-copy').addEventListener('click', () => {
            const item = this.items[this.index];
            if (item) onCopy?.(item);
        });
        root.querySelector('.lb-close').addEventListener('click', () => this.close());
        root.querySelector('.lb-prev').addEventListener('click', () => this.step(-1));
        root.querySelector('.lb-next').addEventListener('click', () => this.step(1));
        root.addEventListener('click', (e) => { if (e.target === root) this.close(); });

        document.addEventListener('keydown', (e) => {
            if (!this.isOpen()) return;
            if (e.key === 'Escape') this.close();
            else if (e.key === 'ArrowLeft') this.step(-1);
            else if (e.key === 'ArrowRight') this.step(1);
        });
    }

    isOpen() { return this.root.classList.contains('open'); }

    open(items, index) {
        this.items = items;
        this.index = index;
        this.root.classList.add('open');
        this.show();
    }

    step(delta) {
        if (!this.items.length) return;
        this.index = (this.index + delta + this.items.length) % this.items.length;
        this.show();
    }

    show() {
        this.teardown();
        const item = this.items[this.index];
        const url = mediaUrl(item.path);

        let el;
        if (item.kind === 'image') {
            el = document.createElement('img');
            el.src = url;
            el.alt = item.name;
        } else {
            el = document.createElement(item.kind === 'video' ? 'video' : 'audio');
            el.src = url;
            el.controls = true;
            el.autoplay = true;
        }
        this.stage.appendChild(el);
        this.caption.textContent = `${item.name}  (${this.index + 1}/${this.items.length})`;
    }

    teardown() {
        const el = this.stage.firstElementChild;
        if (el) {
            if (el.pause) {
                el.pause();
                el.removeAttribute('src');
                el.load(); // release network + decode buffers
            } else {
                el.removeAttribute('src');
            }
            el.remove();
        }
    }

    close() {
        this.teardown();
        this.root.classList.remove('open');
    }
}
