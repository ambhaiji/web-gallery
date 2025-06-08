const imageExtensions = ['.jpg', '.jpeg', '.png', '.gif', '.bmp', '.webp'];

export function isImage(fileName: string): boolean {
  const ext = fileName.slice(fileName.lastIndexOf('.')).toLowerCase();
  return imageExtensions.includes(ext);
}

export function getFileIcon(fileName: string): string {
  const ext = fileName.slice(fileName.lastIndexOf('.')).toLowerCase();
  if (imageExtensions.includes(ext)) {
    return '/icons/image-icon.svg'; // Path to a generic image icon
  }
  // Add more conditions for other file types (video, audio, etc.)
  return '/icons/file-icon.svg'; // Default file icon
} 