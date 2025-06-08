import express from 'express';
import cors from 'cors';
import fs from 'fs';
import path from 'path';
import sharp from 'sharp';

const app = express();
const PORT = 3001;

// Enable CORS for all origins (for local network dev only; restrict as needed)
app.use(cors());

// Only allow these media file types
const MEDIA_EXTENSIONS = [
  '.jpg', '.jpeg', '.png', '.gif', '.bmp', '.webp',
  '.mp4', '.mp3', '.wav', '.webm', '.mov'
];

const THUMBNAIL_CACHE_DIR = path.join(__dirname, '..', '.cache', 'thumbnails');

// Ensure cache directory exists
if (!fs.existsSync(THUMBNAIL_CACHE_DIR)) {
  fs.mkdirSync(THUMBNAIL_CACHE_DIR, { recursive: true });
}

// Helper: List available Windows drives
function getWindowsDrives() {
  const possible = Array.from({ length: 26 }, (_, i) => String.fromCharCode(65 + i) + ':\\');
  return possible.filter(drive => {
    try { return fs.existsSync(drive); } catch { return false; }
  });
}

// List directories and media files (with Windows drive support)
app.get('/api/list', (req, res) => {
  const reqPath = req.query.path ? String(req.query.path) : '';
  // If Windows and path is empty or '/', show drives as "folders"
  if (process.platform === 'win32' && (!reqPath || reqPath === '/')) {
    const drives = getWindowsDrives();
    return res.json({
      path: '/',
      entries: drives.map(drive => ({
        name: drive.replace(':\\', ':'),
        isDirectory: true,
        absPath: drive
      }))
    });
  }

  // Otherwise, normal directory listing
  const dirPath = path.resolve(reqPath);
  fs.readdir(dirPath, { withFileTypes: true }, (err, files) => {
    if (err) {
      return res.status(500).json({ error: `Cannot read directory: ${dirPath}` });
    }
    const entries = files
      .filter(entry =>
        entry.isDirectory() ||
        MEDIA_EXTENSIONS.includes(path.extname(entry.name).toLowerCase())
      )
      .map(entry => ({
        name: entry.name,
        isDirectory: entry.isDirectory(),
        absPath: path.join(dirPath, entry.name)
      }));

    res.json({ path: dirPath, entries });
  });
});

// Serve media files
app.get('/api/file', (req, res) => {
  const filePath = req.query.path ? String(req.query.path) : '';
  const absPath = path.resolve(filePath);

  if (!MEDIA_EXTENSIONS.includes(path.extname(absPath).toLowerCase())) {
    return res.status(403).send('Forbidden file type');
  }
  res.sendFile(absPath);
});

// Generate and serve a thumbnail
app.get('/api/thumbnail', async (req, res) => {
  const imagePath = req.query.path ? String(req.query.path) : '';
  const size = parseInt(String(req.query.size || '200'), 10);

  if (!imagePath || !fs.existsSync(imagePath)) {
    return res.status(404).json({ error: 'Image not found' });
  }

  const imageName = path.basename(imagePath);
  const cacheKey = `${path.basename(imageName, path.extname(imageName))}_${size}.webp`;
  const cachedThumbnailPath = path.join(THUMBNAIL_CACHE_DIR, cacheKey);

  // If thumbnail exists in cache, serve it
  if (fs.existsSync(cachedThumbnailPath)) {
    return res.sendFile(cachedThumbnailPath);
  }

  try {
    // Otherwise, generate it, save to cache, and then serve
    await sharp(imagePath)
      .resize(size, size, { fit: 'inside' })
      .webp({ quality: 80 })
      .toFile(cachedThumbnailPath);
    
    res.sendFile(cachedThumbnailPath);
  } catch (error) {
    res.status(500).json({ error: 'Failed to generate thumbnail' });
  }
});

app.listen(PORT, () => {
  console.log(`Server running on port ${PORT}`);
});
