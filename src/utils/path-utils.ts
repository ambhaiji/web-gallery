export function getParentPath(currentPath: string): string {
  // Windows drive root (e.g., C:\) should go to "/"
  if (/^[A-Z]:\\?$/i.test(currentPath)) return '/';
  if (currentPath === '/' || currentPath === '') return '';
  let trimmed = currentPath.replace(/[\\/]+$/, '');
  const sep = trimmed.includes('\\') ? '\\' : '/';
  const parts = trimmed.split(sep);
  parts.pop();
  let parent = parts.join(sep);
  if (!parent || /^[A-Z]:$/i.test(parent)) parent += sep;
  return parent || '/';
} 