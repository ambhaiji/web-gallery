import { formatFileSize, getFileType } from './utils.js';

export class UI {
    constructor() {
        this.fileList = document.getElementById('fileList');
        this.lightbox = document.getElementById('lightbox');
        this.lightboxMedia = document.getElementById('lightboxMedia');
        this.toast = document.getElementById('toast');
        this.emptyState = document.getElementById('emptyState');
    }

    clearFiles() {
        this.fileList.innerHTML = '';
        this.showEmptyState(true);
    }

    showEmptyState(show) {
        this.emptyState.style.display = show ? 'block' : 'none';
        this.fileList.style.display = show ? 'none' : 'grid';
    }

    renderFiles(files) {
        this.fileList.innerHTML = '';

        if (files.length === 0) {
            this.showEmptyState(true);
            return;
        }

        this.showEmptyState(false);

        const fragment = document.createDocumentFragment();

        files.forEach((file, index) => {
            const card = this.createFileCard(file, index);
            fragment.appendChild(card);
        });

        this.fileList.appendChild(fragment);
    }

    createFileCard(file, index) {
        const div = document.createElement('div');
        div.className = 'file-card';
        div.dataset.index = index;

        const type = getFileType(file.type);
        let previewContent = '';

        if (type === 'image') {
            previewContent = `<img src="${URL.createObjectURL(file)}" alt="${file.name}" loading="lazy">`;
        } else if (type === 'video') {
            previewContent = `<video src="${URL.createObjectURL(file)}#t=0.1" preload="metadata"></video>`;
        } else {
            previewContent = `<div class="file-icon">📄</div>`;
        }

        div.innerHTML = `
            <div class="file-preview">
                ${previewContent}
            </div>
            <div class="file-info">
                <div class="file-name" title="${file.name}">${file.name}</div>
                <div class="file-meta">
                    <span>${formatFileSize(file.size)}</span>
                    <span>${type.toUpperCase()}</span>
                </div>
            </div>
        `;

        div.addEventListener('click', () => {
            document.dispatchEvent(new CustomEvent('file-click', { detail: { index } }));
        });

        return div;
    }

    openLightbox(file) {
        const type = getFileType(file.type);
        this.lightboxMedia.innerHTML = '';

        let mediaElement;
        if (type === 'image') {
            mediaElement = document.createElement('img');
            mediaElement.className = 'lightbox-media';
            mediaElement.src = URL.createObjectURL(file);
        } else if (type === 'video') {
            mediaElement = document.createElement('video');
            mediaElement.className = 'lightbox-media';
            mediaElement.src = URL.createObjectURL(file);
            mediaElement.controls = true;
            mediaElement.autoplay = true;
        }

        if (mediaElement) {
            this.lightboxMedia.appendChild(mediaElement);
            this.lightbox.classList.add('active');
        }
    }

    closeLightbox() {
        this.lightbox.classList.remove('active');
        this.lightboxMedia.innerHTML = '';
    }

    showToast(message, type = 'error') {
        this.toast.textContent = message;
        this.toast.className = `toast show ${type}`;
        setTimeout(() => {
            this.toast.classList.remove('show');
        }, 3000);
    }

    updateThemeIcon(isDark) {
        const btn = document.getElementById('themeToggle');
        btn.innerHTML = isDark ? '☀️ Light Mode' : '🌙 Dark Mode';
    }
}
