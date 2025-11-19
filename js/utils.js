/**
 * Format file size in bytes to human readable string
 * @param {number} bytes 
 * @returns {string}
 */
export function formatFileSize(bytes) {
    if (bytes === 0) return '0 Bytes';
    const k = 1024;
    const sizes = ['Bytes', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(2)) + ' ' + sizes[i];
}

/**
 * Get file type category from MIME type
 * @param {string} mimeType 
 * @returns {string} 'image', 'video', or 'other'
 */
export function getFileType(mimeType) {
    if (mimeType.startsWith('image/')) return 'image';
    if (mimeType.startsWith('video/')) return 'video';
    return 'other';
}

/**
 * Sort files based on criteria
 * @param {Array} files 
 * @param {string} sortBy 'name-asc', 'name-desc', 'size-asc', 'size-desc'
 * @returns {Array}
 */
export function sortFiles(files, sortBy) {
    return [...files].sort((a, b) => {
        switch (sortBy) {
            case 'name-asc':
                return a.name.localeCompare(b.name);
            case 'name-desc':
                return b.name.localeCompare(a.name);
            case 'size-asc':
                return a.size - b.size;
            case 'size-desc':
                return b.size - a.size;
            default:
                return 0;
        }
    });
}

/**
 * Filter files by search query
 * @param {Array} files 
 * @param {string} query 
 * @returns {Array}
 */
export function filterFiles(files, query) {
    if (!query) return files;
    const lowerQuery = query.toLowerCase();
    return files.filter(file => file.name.toLowerCase().includes(lowerQuery));
}

/**
 * Debounce function for search input
 * @param {Function} func 
 * @param {number} wait 
 */
export function debounce(func, wait) {
    let timeout;
    return function executedFunction(...args) {
        const later = () => {
            clearTimeout(timeout);
            func(...args);
        };
        clearTimeout(timeout);
        timeout = setTimeout(later, wait);
    };
}
