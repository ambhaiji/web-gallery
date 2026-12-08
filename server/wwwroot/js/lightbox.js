// Accessible, touch-native Lightbox for mixed media (image / video / audio):
// - WCAG 2.2 AA modal dialog: role="dialog", aria-modal, focus trap, inert background, focus restore
// - Safe mixed-media traversal: renderToken + strict video/audio teardown (pause, clear src, load())
// - Touch gestures: horizontal swipe (prev/next), vertical swipe-down (close), double-tap & pinch zoom
// - Cross-browser (Chrome, Firefox, Safari): never hijacks arrow keys when video/audio has focus
import { mediaUrl, formatSize, formatDuration, formatDate, extOf, svgIcon } from './util.js';

export class Lightbox {
    constructor(root, { onCopy, onOpen, onClose, onStep, onOpenFolder, getDuration, announce } = {}) {
        this.root = root;
        this.onCopy = onCopy;
        this.onOpen = onOpen;
        this.onClose = onClose;
        this.onStep = onStep;
        this.onOpenFolder = onOpenFolder;
        this.getDuration = getDuration;
        this.announce = announce;

        this.stage = root.querySelector('.lb-stage');
        this.titleEl = root.querySelector('#lbTitle');
        this.footerTitleEl = root.querySelector('.lb-footer-title');
        this.counterEl = root.querySelector('.lb-counter');
        this.metaEl = root.querySelector('.lb-meta');
        this.infoPanel = root.querySelector('.lb-info');
        this.infoList = root.querySelector('.lb-info-list');
        this.infoBtn = root.querySelector('.lb-info-btn');
        this.infoCloseBtn = root.querySelector('.lb-info-close');
        this.downloadLink = root.querySelector('.lb-download');
        this.shareBtn = root.querySelector('.lb-share');
        this.copyBtn = root.querySelector('.lb-copy');
        this.closeBtn = root.querySelector('.lb-close');
        this.prevBtn = root.querySelector('.lb-prev');
        this.nextBtn = root.querySelector('.lb-next');
        this.zoomResetBtn = root.querySelector('.lb-zoom-reset');

        this.items = [];
        this.index = -1;
        this.opener = null;
        this.renderToken = 0;
        this.zoom = 1;
        this.panX = 0;
        this.panY = 0;
        this.gesture = null;
        this.mousePan = null;
        this.suppressStageClick = false;
        this.lastTapTime = 0;

        if (this.shareBtn && typeof navigator.share !== 'function') {
            this.shareBtn.hidden = true;
        }

        this.bindEvents();
    }

    bindEvents() {
        this.copyBtn?.addEventListener('click', () => {
            const item = this.items[this.index];
            if (item) this.onCopy?.(item);
        });
        this.shareBtn?.addEventListener('click', async () => {
            const item = this.items[this.index];
            if (!item || typeof navigator.share !== 'function') return;
            try {
                await navigator.share({
                    title: item.name,
                    url: new URL(mediaUrl(item.path), location.href).href,
                });
            } catch { /* user cancelled */ }
        });
        this.infoBtn?.addEventListener('click', () => this.toggleInfo());
        if (this.infoCloseBtn) {
            this.infoCloseBtn.appendChild(svgIcon('close', 16));
            this.infoCloseBtn.addEventListener('click', () => this.toggleInfo(false));
        }
        this.closeBtn?.addEventListener('click', () => this.close());
        this.prevBtn?.addEventListener('click', () => this.step(-1));
        this.nextBtn?.addEventListener('click', () => this.step(1));
        this.zoomResetBtn?.addEventListener('click', () => this.resetZoom());

        // Backdrop click closes; double-click/double-tap zooms in/out anchored at pointer
        this.stage.addEventListener('click', (e) => {
            if (this.suppressStageClick) {
                this.suppressStageClick = false;
                return;
            }
            if (e.target === this.stage) {
                this.close();
            } else if (e.target.tagName === 'IMG') {
                const now = Date.now();
                if (now - this.lastTapTime < 280) {
                    this.lastTapTime = 0;
                    this.toggleZoom(e.clientX, e.clientY);
                } else {
                    this.lastTapTime = now;
                    if (this.zoom === 1) {
                        setTimeout(() => {
                            if (this.lastTapTime === now && this.isOpen() && this.zoom === 1) {
                                this.root.classList.toggle('hud-hidden');
                            }
                        }, 290);
                    }
                }
            }
        });

        // Desktop scroll-to-zoom (cursor-anchored, Chrome/Firefox/Safari compatible)
        this.stage.addEventListener('wheel', (e) => this.onWheel(e), { passive: false });

        // Desktop touch-like mouse-drag panning while zoomed in
        this.stage.addEventListener('mousedown', (e) => this.onMouseDown(e));

        window.addEventListener('resize', () => {
            if (!this.isOpen() || this.zoom <= 1) return;
            const img = this.stage.querySelector('img.lb-image');
            if (img) {
                this.clampPan(img);
                this.applyZoom(img);
            }
        });

        document.addEventListener('keydown', (e) => this.onKeyDown(e));

        // Touch gestures on stage (works reliably across iOS Safari, Android Chrome, Firefox)
        this.stage.addEventListener('touchstart', (e) => this.onTouchStart(e), { passive: true });
        this.stage.addEventListener('touchmove', (e) => this.onTouchMove(e), { passive: false });
        this.stage.addEventListener('touchend', (e) => this.onTouchEnd(e), { passive: true });
        this.stage.addEventListener('touchcancel', () => this.cancelGesture(), { passive: true });
    }

    isOpen() { return this.root.classList.contains('open'); }

    setBackgroundInert(inert) {
        for (const el of document.querySelectorAll('[data-app-shell]')) {
            if ('inert' in el) el.inert = inert;
            if (inert) el.setAttribute('aria-hidden', 'true');
            else el.removeAttribute('aria-hidden');
        }
    }

    open(items, index, openerEl = null) {
        if (!items.length || index < 0) return;
        this.items = items;
        this.index = index;
        this.opener = openerEl || document.activeElement;
        this.root.classList.add('open');
        this.root.classList.remove('hud-hidden');
        this.setBackgroundInert(true);
        this.onOpen?.();
        this.show();
        this.closeBtn?.focus({ preventScroll: true });
    }

    step(delta) {
        if (this.items.length <= 1) return;
        this.index = (this.index + delta + this.items.length) % this.items.length;
        this.root.classList.remove('hud-hidden');
        this.show();
        this.onStep?.(this.items[this.index], this.index);
    }

    show() {
        const token = ++this.renderToken;
        this.teardown();
        this.resetZoom();

        const item = this.items[this.index];
        const url = mediaUrl(item.path);
        const multiple = this.items.length > 1;
        if (this.prevBtn) this.prevBtn.hidden = !multiple;
        if (this.nextBtn) this.nextBtn.hidden = !multiple;

        if (this.titleEl) this.titleEl.textContent = item.name;
        if (this.footerTitleEl) this.footerTitleEl.textContent = item.name;
        if (this.counterEl) this.counterEl.textContent = `${this.index + 1} / ${this.items.length}`;
        if (this.downloadLink) {
            this.downloadLink.href = url;
            this.downloadLink.download = item.name;
        }

        const ext = extOf(item.name);
        const sizeStr = formatSize(item.size);
        this.updateMetaText(item, null);

        if (item.kind === 'image') {
            const img = document.createElement('img');
            img.className = 'lb-media lb-image';
            img.alt = item.name;
            img.decoding = 'async';
            img.fetchPriority = 'high';
            img.draggable = false;
            img.src = url;
            img.onerror = () => {
                if (token !== this.renderToken) return;
                this.renderMediaError(item, 'Could not load image');
            };
            this.stage.appendChild(img);
        } else if (item.kind === 'video') {
            const video = document.createElement('video');
            video.className = 'lb-media lb-video';
            video.src = url;
            video.controls = true;
            video.playsInline = true;
            video.setAttribute('playsinline', '');
            video.preload = 'metadata';
            video.autoplay = true;
            video.addEventListener('error', () => {
                if (token !== this.renderToken) return;
                this.renderMediaError(item, 'Browser cannot play this video codec');
            });
            video.addEventListener('loadedmetadata', () => {
                if (token !== this.renderToken) return;
                if (isFinite(video.duration)) this.updateMetaText(item, video.duration);
            });
            this.stage.appendChild(video);
        } else {
            // Audio: rich visual card so mixed-media traversal feels intentional & never empty
            const card = document.createElement('div');
            card.className = 'lb-audio-card';
            const art = document.createElement('div');
            art.className = 'lb-audio-art';
            art.appendChild(svgIcon('audio', 56));
            const label = document.createElement('div');
            label.className = 'lb-audio-name';
            label.textContent = item.name;
            const sub = document.createElement('div');
            sub.className = 'lb-audio-sub';
            sub.textContent = [ext, sizeStr].filter(Boolean).join('  ');

            const audio = document.createElement('audio');
            audio.className = 'lb-audio';
            audio.src = url;
            audio.controls = true;
            audio.preload = 'metadata';
            audio.autoplay = true;
            audio.addEventListener('loadedmetadata', () => {
                if (token !== this.renderToken) return;
                if (isFinite(audio.duration)) this.updateMetaText(item, audio.duration);
            });
            audio.addEventListener('error', () => {
                if (token !== this.renderToken) return;
                sub.textContent = 'Browser cannot decode this audio format';
            });

            card.append(art, label, sub, audio);
            this.stage.appendChild(card);
        }

        if ((item.kind === 'video' || item.kind === 'audio') && this.getDuration) {
            this.getDuration(item, (d) => {
                if (token !== this.renderToken) return;
                if (d) this.updateMetaText(item, d);
            });
        }

        this.renderInfo(item, null);
        this.announce?.(`Viewing ${item.name}, item ${this.index + 1} of ${this.items.length}`);
    }

    renderMediaError(item, msg) {
        const box = document.createElement('div');
        box.className = 'lb-error';
        box.append(
            svgIcon(item.kind === 'video' ? 'video' : 'image', 40),
            Object.assign(document.createElement('p'), { textContent: msg }),
            Object.assign(document.createElement('a'), {
                href: mediaUrl(item.path),
                download: item.name,
                className: 'lb-error-link',
                textContent: 'Download original file',
            }),
        );
        this.stage.replaceChildren(box);
    }

    updateMetaText(item, duration) {
        const parts = [extOf(item.name), formatSize(item.size), formatDuration(duration)].filter(Boolean);
        if (this.metaEl) this.metaEl.textContent = parts.join('   ');
        if (this.infoPanel && !this.infoPanel.hidden) this.renderInfo(item, duration);
    }

    renderInfo(item, duration) {
        if (!this.infoList) return;
        const rows = [
            ['File name', item.name, true],
            ['Kind', `${item.kind[0].toUpperCase()}${item.kind.slice(1)} (${extOf(item.name) || 'Unknown'})`, false],
            ['Size', formatSize(item.size) || '0 B', false],
        ];
        if (duration) rows.push(['Duration', formatDuration(duration), false]);
        if (item.mtime) rows.push(['Modified', formatDate(item.mtime), false]);
        if (item.relDir) rows.push(['Subfolder', item.relDir, true]);
        rows.push(['Server path', item.path, true]);

        const nodes = rows.map(([k, v, full]) => {
            const dt = document.createElement('dt');
            dt.textContent = k;
            const dd = document.createElement('dd');
            dd.textContent = v;
            const wrap = document.createElement('div');
            wrap.className = `lb-info-row${full ? ' full' : ''}`;
            wrap.append(dt, dd);
            return wrap;
        });

        if (item.relDir && this.onOpenFolder) {
            const btn = document.createElement('button');
            btn.type = 'button';
            btn.className = 'lb-open-folder';
            btn.append(svgIcon('folder', 15), Object.assign(document.createElement('span'), {
                textContent: 'Open containing folder',
            }));
            btn.addEventListener('click', () => {
                const idx = Math.max(item.path.lastIndexOf('\\'), item.path.lastIndexOf('/'));
                const folder = idx > 0 ? item.path.slice(0, idx) : '';
                if (folder) {
                    this.close({ suppressHistoryBack: true });
                    this.onOpenFolder(folder);
                }
            });
            nodes.push(btn);
        }

        this.infoList.replaceChildren(...nodes);
    }

    toggleInfo(force) {
        if (!this.infoPanel) return;
        const open = force !== undefined ? force : this.infoPanel.hidden;
        this.infoPanel.hidden = !open;
        this.root.classList.toggle('info-open', open);
        this.infoBtn?.setAttribute('aria-expanded', String(open));
        if (open && this.items[this.index]) {
            const item = this.items[this.index];
            this.renderInfo(item, null);
            this.getDuration?.(item, (d) => {
                if (this.items[this.index] === item && d) this.renderInfo(item, d);
            });
        }
    }

    clampPan(img) {
        if (!img || this.zoom <= 1) {
            this.panX = 0;
            this.panY = 0;
            return;
        }
        const scaledW = img.offsetWidth * this.zoom;
        const scaledH = img.offsetHeight * this.zoom;
        const maxX = Math.max(0, (scaledW - this.stage.clientWidth) / 2);
        const maxY = Math.max(0, (scaledH - this.stage.clientHeight) / 2);
        this.panX = Math.max(-maxX, Math.min(maxX, this.panX));
        this.panY = Math.max(-maxY, Math.min(maxY, this.panY));
    }

    zoomAt(nextZoom, clientX = null, clientY = null) {
        const img = this.stage.querySelector('img.lb-image');
        if (!img) return;
        const prevZoom = this.zoom;
        const clamped = Math.max(1, Math.min(6, nextZoom));
        if (clamped <= 1.02) {
            this.resetZoom();
            return;
        }

        if (clientX !== null && clientY !== null) {
            const rect = this.stage.getBoundingClientRect();
            const ox = clientX - (rect.left + rect.width / 2);
            const oy = clientY - (rect.top + rect.height / 2);
            const ratio = clamped / prevZoom;
            this.panX = ox - (ox - this.panX) * ratio;
            this.panY = oy - (oy - this.panY) * ratio;
        }

        this.zoom = clamped;
        this.clampPan(img);
        this.applyZoom(img);
    }

    toggleZoom(clientX = null, clientY = null) {
        const img = this.stage.querySelector('img.lb-image');
        if (!img) return;
        if (this.zoom > 1) {
            this.resetZoom();
        } else {
            this.zoomAt(2.5, clientX, clientY);
        }
    }

    resetZoom() {
        this.zoom = 1;
        this.panX = 0;
        this.panY = 0;
        this.stage.classList.remove('is-zoomed', 'is-panning');
        const img = this.stage.querySelector('img.lb-image');
        if (img) {
            img.style.transform = '';
            img.style.transition = '';
        }
        if (this.zoomResetBtn) this.zoomResetBtn.hidden = true;
    }

    applyZoom(img) {
        img.style.transform = `translate3d(${this.panX}px, ${this.panY}px, 0) scale(${this.zoom})`;
        this.stage.classList.toggle('is-zoomed', this.zoom > 1.01);
        if (this.zoomResetBtn) {
            this.zoomResetBtn.hidden = this.zoom <= 1.01;
            this.zoomResetBtn.textContent = `${Math.round(this.zoom * 100)}%`;
        }
    }

    onWheel(e) {
        if (!this.isOpen()) return;
        const img = this.stage.querySelector('img.lb-image');
        if (!img) return;
        e.preventDefault();

        // Normalize Firefox line-mode (deltaMode === 1) and clamp spikes
        let dy = e.deltaY;
        if (e.deltaMode === 1) dy *= 18;
        else if (e.deltaMode === 2) dy *= 300;
        dy = Math.max(-200, Math.min(200, dy));

        const intensity = e.ctrlKey ? 0.01 : 0.0022;
        const factor = Math.exp(-dy * intensity);
        this.zoomAt(this.zoom * factor, e.clientX, e.clientY);
    }

    onMouseDown(e) {
        if (!this.isOpen() || e.button !== 0 || this.zoom <= 1) return;
        const img = this.stage.querySelector('img.lb-image');
        if (!img) return;
        e.preventDefault();

        const startX = e.clientX;
        const startY = e.clientY;
        const startPanX = this.panX;
        const startPanY = this.panY;
        let moved = false;

        const onMove = (ev) => {
            const dx = ev.clientX - startX;
            const dy = ev.clientY - startY;
            if (!moved && Math.hypot(dx, dy) > 3) {
                moved = true;
                this.stage.classList.add('is-panning');
            }
            if (moved) {
                this.panX = startPanX + dx;
                this.panY = startPanY + dy;
                this.clampPan(img);
                this.applyZoom(img);
            }
        };

        const onUp = () => {
            window.removeEventListener('mousemove', onMove);
            window.removeEventListener('mouseup', onUp);
            window.removeEventListener('blur', onUp);
            this.stage.classList.remove('is-panning');
            if (moved) {
                this.suppressStageClick = true;
                setTimeout(() => { this.suppressStageClick = false; }, 60);
            }
        };

        window.addEventListener('mousemove', onMove);
        window.addEventListener('mouseup', onUp);
        window.addEventListener('blur', onUp);
    }

    onTouchStart(e) {
        if (!this.isOpen()) return;
        // Ignore touches that start directly on native video/audio controls
        if (e.target.closest('video, audio, button, a')) {
            // Allow horizontal swipe on upper portion of video, skip bottom 64px controls area
            if (e.target.tagName === 'VIDEO') {
                const rect = e.target.getBoundingClientRect();
                const y = e.touches[0]?.clientY ?? 0;
                if (y > rect.bottom - 64) {
                    this.gesture = null;
                    return;
                }
            } else {
                this.gesture = null;
                return;
            }
        }

        if (e.touches.length === 2) {
            const img = this.stage.querySelector('img.lb-image');
            if (!img) return;
            const dist = Math.hypot(
                e.touches[0].clientX - e.touches[1].clientX,
                e.touches[0].clientY - e.touches[1].clientY,
            );
            this.gesture = { mode: 'pinch', startDist: dist, startZoom: this.zoom, img };
            return;
        }

        if (e.touches.length === 1) {
            const t = e.touches[0];
            this.gesture = {
                mode: this.zoom > 1 ? 'pan' : 'swipe',
                startX: t.clientX,
                startY: t.clientY,
                startPanX: this.panX,
                startPanY: this.panY,
                startTime: Date.now(),
                dx: 0,
                dy: 0,
                axis: null,
            };
        }
    }

    onTouchMove(e) {
        if (!this.gesture) return;
        if (this.gesture.mode === 'pinch' && e.touches.length === 2) {
            e.preventDefault();
            const dist = Math.hypot(
                e.touches[0].clientX - e.touches[1].clientX,
                e.touches[0].clientY - e.touches[1].clientY,
            );
            this.zoom = Math.max(1, Math.min(6, this.gesture.startZoom * (dist / this.gesture.startDist)));
            if (this.zoom <= 1.02) { this.resetZoom(); return; }
            this.clampPan(this.gesture.img);
            this.applyZoom(this.gesture.img);
            return;
        }

        if (e.touches.length !== 1) return;
        const t = e.touches[0];
        const dx = t.clientX - this.gesture.startX;
        const dy = t.clientY - this.gesture.startY;
        this.gesture.dx = dx;
        this.gesture.dy = dy;

        if (this.gesture.mode === 'pan') {
            const img = this.stage.querySelector('img.lb-image');
            if (!img) return;
            e.preventDefault();
            this.panX = this.gesture.startPanX + dx;
            this.panY = this.gesture.startPanY + dy;
            this.clampPan(img);
            this.applyZoom(img);
            return;
        }

        if (!this.gesture.axis && (Math.abs(dx) > 10 || Math.abs(dy) > 10)) {
            this.gesture.axis = Math.abs(dx) > Math.abs(dy) ? 'x' : 'y';
        }
        if (this.gesture.axis === 'x' && this.items.length > 1) {
            e.preventDefault();
            this.stage.style.transition = 'none';
            this.stage.style.transform = `translate3d(${dx}px, 0, 0)`;
        } else if (this.gesture.axis === 'y' && dy > 0) {
            e.preventDefault();
            this.stage.style.transition = 'none';
            const scale = Math.max(0.84, 1 - dy / 900);
            this.stage.style.transform = `translate3d(0, ${dy}px, 0) scale(${scale})`;
            this.root.style.opacity = String(Math.max(0.35, 1 - dy / 420));
        }
    }

    onTouchEnd() {
        if (!this.gesture) return;
        const g = this.gesture;
        this.gesture = null;

        this.stage.style.transition = 'transform 180ms ease-out';
        this.stage.style.transform = '';
        this.root.style.opacity = '';

        if (g.mode === 'swipe') {
            const dt = Math.max(1, Date.now() - g.startTime);
            const vx = Math.abs(g.dx) / dt;
            if (g.axis === 'x' && (Math.abs(g.dx) > 56 || (Math.abs(g.dx) > 24 && vx > 0.35))) {
                this.step(g.dx < 0 ? 1 : -1);
            } else if (g.axis === 'y' && g.dy > 96) {
                this.close();
            }
        }
    }

    cancelGesture() {
        this.gesture = null;
        this.stage.style.transform = '';
        this.root.style.opacity = '';
    }

    onKeyDown(e) {
        if (!this.isOpen()) return;

        // Trap Tab focus within lightbox dialog
        if (e.key === 'Tab') {
            const focusables = [...this.root.querySelectorAll(
                'button:not([hidden]):not(:disabled), a[href]:not([hidden]), video[controls], audio[controls], [tabindex="0"]'
            )].filter((el) => el.offsetParent !== null);
            if (!focusables.length) return;
            const first = focusables[0];
            const last = focusables[focusables.length - 1];
            if (e.shiftKey && document.activeElement === first) {
                e.preventDefault();
                last.focus();
            } else if (!e.shiftKey && document.activeElement === last) {
                e.preventDefault();
                first.focus();
            }
            return;
        }

        if (e.key === 'Escape') {
            e.preventDefault();
            if (this.infoPanel && !this.infoPanel.hidden) this.toggleInfo(false);
            else this.close();
            return;
        }

        const inPlayer = document.activeElement?.tagName === 'VIDEO' || document.activeElement?.tagName === 'AUDIO';

        if (e.key === '[' || (e.key === 'ArrowLeft' && !inPlayer)) {
            e.preventDefault();
            this.step(-1);
        } else if (e.key === ']' || (e.key === 'ArrowRight' && !inPlayer)) {
            e.preventDefault();
            this.step(1);
        } else if (e.key === 'i' || e.key === 'I') {
            e.preventDefault();
            this.toggleInfo();
        } else if (e.key === '+' || e.key === '=') {
            const img = this.stage.querySelector('img.lb-image');
            if (img) {
                e.preventDefault();
                this.zoomAt(this.zoom + 0.5);
            }
        } else if (e.key === '-') {
            const img = this.stage.querySelector('img.lb-image');
            if (img) {
                e.preventDefault();
                this.zoomAt(this.zoom - 0.5);
            }
        } else if (e.key === '0') {
            this.resetZoom();
        }
    }

    teardown() {
        for (const media of this.stage.querySelectorAll('video, audio')) {
            media.pause();
            media.removeAttribute('src');
            media.load(); // release network & decode buffers across Chrome/Firefox/Safari
        }
        for (const img of this.stage.querySelectorAll('img')) {
            img.removeAttribute('src');
        }
        this.stage.replaceChildren();
    }

    close({ fromHistory = false, suppressHistoryBack = false } = {}) {
        if (!this.isOpen()) return;
        this.renderToken++;
        this.teardown();
        this.toggleInfo(false);
        this.resetZoom();
        this.root.classList.remove('open', 'hud-hidden');
        this.setBackgroundInert(false);

        const lastItem = this.items[this.index];
        const opener = this.opener;
        this.opener = null;
        this.onClose?.({ fromHistory, suppressHistoryBack, item: lastItem });
        if (!suppressHistoryBack && opener && opener.isConnected && typeof opener.focus === 'function') {
            opener.focus({ preventScroll: true });
        }
    }
}
