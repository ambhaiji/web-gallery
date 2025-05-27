import express, { Request, Response } from 'express';
import fs from 'fs';
import path from 'path';

const app = express();
const port = process.env.PORT || 3001; // Different port from the frontend dev server

// List of supported image and video extensions
const imageExtensions = ['.jpg', '.jpeg', '.png', '.gif'];
const videoExtensions = ['.mp4', '.mov', '.avi', '.mkv'];
const mediaExtensions = [...imageExtensions, ...videoExtensions];

app.get('/api/media', (req: Request, res: Response) => {
  const directoryPath = req.query.directoryPath as string;

  if (!directoryPath) {
    return res.status(400).json({ error: 'directoryPath query parameter is required' });
  }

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
    res.json(mediaFiles);
  } catch (error) {
    console.error('Error scanning directory:', error);
    res.status(500).json({ error: 'Failed to scan directory' });
  }
});

app.listen(port, () => {
  console.log(`Backend server listening on port ${port}`);
});
