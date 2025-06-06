import express, { Request, Response } from 'express';
import fs from 'fs';
import path from 'path';

const app = express();
const port = process.env.PORT || 3001; // Different port from the frontend dev server

// List of supported image and video extensions
const imageExtensions = ['.jpg', '.jpeg', '.png', '.gif'];
const videoExtensions = ['.mp4', '.mov', '.avi', '.mkv'];
const mediaExtensions = [...imageExtensions, ...videoExtensions];

const DEFAULT_DIRECTORY = path.join(process.cwd(), 'public', 'media');

app.get('/api/media', (req: Request, res: Response) => {
  const directoryPath = req.query.directoryPath as string || DEFAULT_DIRECTORY;

  if (!fs.existsSync(directoryPath) || !fs.lstatSync(directoryPath).isDirectory()) {
    return res.status(404).json({ error: 'Directory not found or is not a directory' });
  }

  const getMediaFilesRecursively = (dir: string): string[] => {
    let files: string[] = [];
    const items = fs.readdirSync(dir);

    items.forEach(item => {
      const fullPath = path.join(dir, item);
      const stat = fs.lstatSync(fullPath);

      if (stat.isDirectory()) {
        files = files.concat(getMediaFilesRecursively(fullPath));
      } else {
        const ext = path.extname(item).toLowerCase();
        if (mediaExtensions.includes(ext)) {
          files.push(path.resolve(fullPath)); // Return absolute path
        }
      }
    });
    return files;
  };

  try {
    const mediaFiles = getMediaFilesRecursively(directoryPath);
    // Serve media files from the public/media directory
    const mediaUrls = mediaFiles.map(file => `/media/${path.basename(file)}`);
    res.json(mediaUrls);
  } catch (error: any) {
    res.status(404).json({ error: error.message });
  }
});

app.listen(port, () => {
  console.log(`Backend server listening on port ${port}`);
});
