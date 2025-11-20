import { sortFiles, filterFiles, debounce } from './utils.js';
import { UI } from './ui.js';

class App {
    constructor() {
        this.ui = new UI();
        this.files = [];              // now stores lightweight metadata
        this.filteredFiles = [];
        this.currentSort = 'name-asc';
        this.searchQuery = '';
        this.currentDirectoryHandle = null;
        this.currentFileIndex = -1;

        this.init();
    }

    init() {
        this.bindEvents();
        this.checkSupport();
        this.loadTheme();
    }

    bindEvents() {
        // Buttons
        document.getElementById('selectDir').addEventListener('click', () => this.selectDirectory());
        document.getElementById('clearBtn').addEventListener('click', () => this.clearFiles());
        document.getElementById('themeToggle').addEventListener('click', () => this.toggleTheme());

        // Search & Sort
        const searchInput = document.getElementById('searchInput');
        searchInput.addEventListener('input', debounce((e) => {
            this.searchQuery = e.target.value;
            this.updateView();
        }, 300));

        document.getElementById('sortSelect').addEventListener('change', (e) => {
            this.currentSort = e.target.value;
            this.updateView();
        });

        // Lightbox
        document.addEventListener('file-click', (e) => {
            // UI renders filteredFiles in order, so this index maps to filteredFiles
            this.currentFileIndex = e.detail.index;
            this.openLightbox(this.currentFileIndex);
        });

        document.querySelector('.lightbox-close').addEventListener('click', () => this.ui.closeLightbox());
        document.querySelector('.prev-btn').addEventListener('click', (e) => {
            e.stopPropagation();
            this.navigateLightbox(-1);
        });
        document.querySelector('.next-btn').addEventListener('click', (e) => {
            e.stopPropagation();
            this.navigateLightbox(1);
        });

        // Close lightbox on background click
        document.getElementById('lightbox').addEventListener('click', (e) => {
            if (e.target.id === 'lightbox') {
                this.ui.closeLightbox();
            }
        });

        // Keyboard navigation
        document.addEventListener('keydown', (e) => {
            if (!document.getElementById('lightbox').classList.contains('active')) return;

            if (e.key === 'Escape') this.ui.closeLightbox();
            if (e.key === 'ArrowLeft') this.navigateLightbox(-1);
            if (e.key === 'ArrowRight') this.navigateLightbox(1);
        });

        // Drag and Drop
        document.addEventListener('dragover', (e) => {
            e.preventDefault();
            document.querySelector('.drag-overlay').classList.add('active');
        });

        document.querySelector('.drag-overlay').addEventListener('dragleave', (e) => {
            e.preventDefault();
            document.querySelector('.drag-overlay').classList.remove('active');
        });

        document.querySelector('.drag-overlay').addEventListener('drop', async (e) => {
            e.preventDefault();
            document.querySelector('.drag-overlay').classList.remove('active');

            const items = [...e.dataTransfer.items];
            const dirItem = items.find(item => item.kind === 'file' && item.webkitGetAsEntry().isDirectory);

            if (dirItem) {
                try {
                    if (dirItem.getAsFileSystemHandle) {
                        const handle = await dirItem.getAsFileSystemHandle();
                        if (handle.kind === 'directory') {
                            this.currentDirectoryHandle = handle;
                            this.loadFiles(handle);
                        }
                    } else {
                        this.ui.showToast('Drag and drop folder not fully supported in this browser. Use "Select Directory".');
                    }
                } catch (err) {
                    console.error(err);
                    this.ui.showToast('Error accessing dropped folder');
                }
            }
        });
    }

    checkSupport() {
        if (!window.showDirectoryPicker) {
            this.ui.showToast('Your browser does not support the File System Access API.', 'error');
            document.getElementById('selectDir').disabled = true;
        }
    }

    async selectDirectory() {
        try {
            this.currentDirectoryHandle = await window.showDirectoryPicker({
                mode: 'read'
            });
            await this.loadFiles(this.currentDirectoryHandle);
        } catch (err) {
            if (err.name !== 'AbortError') {
                this.ui.showToast(`Error: ${err.message}`);
            }
        }
    }

    async loadFiles(dirHandle) {
		this.files = [];
		this.filteredFiles = [];
		this.ui.clearFiles();

		try {
			const MAX_FILES = 200;
			let count = 0;
			const self = this;

			async function recurse(handle) {
				for await (const entry of handle.values()) {
					if (count >= MAX_FILES) return;

					if (entry.kind === 'file') {
						const file = await entry.getFile();
						if (file.type.startsWith('image/') || file.type.startsWith('video/')) {
							// store File objects, not metadata
							self.files.push(file);
							count++;
						}
					} else if (entry.kind === 'directory') {
						await recurse(entry);
					}
				}
			}

			await recurse(dirHandle);
			this.updateView();

			if (this.files.length === 0) {
				this.ui.showToast('No media files found in this directory', 'info');
			} else {
				this.ui.showToast(`Indexed ${this.files.length} files`, 'success');
			}

		} catch (err) {
			this.ui.showToast(`Error loading files: ${err.message}`);
		}
	}


    async getFileAt(index) {
		const file = this.filteredFiles[index];
		return file || null; // already a File
	}

    updateView() {
		let result = filterFiles(this.files, this.searchQuery);
		result = sortFiles(result, this.currentSort);
		this.filteredFiles = result;

		const page = result.slice(0, this.pageSize); // e.g. 100
		this.ui.renderFiles(page);
	}

    clearFiles() {
        this.files = [];
        this.filteredFiles = [];
        this.currentDirectoryHandle = null;
        this.currentFileIndex = -1;
        this.ui.clearFiles();
    }

    async openLightbox(index) {
        if (index >= 0 && index < this.filteredFiles.length) {
            this.currentFileIndex = index;
            const file = await this.getFileAt(index); // load only when needed
            if (file) this.ui.openLightbox(file);
        }
    }

    navigateLightbox(direction) {
        const newIndex = this.currentFileIndex + direction;
        if (newIndex >= 0 && newIndex < this.filteredFiles.length) {
            this.openLightbox(newIndex);
        }
    }

    toggleTheme() {
        const isDark = document.documentElement.getAttribute('data-theme') === 'dark';
        const newTheme = isDark ? 'light' : 'dark';
        document.documentElement.setAttribute('data-theme', newTheme);
        localStorage.setItem('theme', newTheme);
        this.ui.updateThemeIcon(!isDark);
    }

    loadTheme() {
        const savedTheme = localStorage.getItem('theme') || 'light';
        document.documentElement.setAttribute('data-theme', savedTheme);
        this.ui.updateThemeIcon(savedTheme === 'dark');
    }
}

// Start the app
new App();
