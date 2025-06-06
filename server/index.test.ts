import express from 'express';
import request from 'supertest';
import fs from 'fs';
import path from 'path';

// Helper function to get media files recursively
function getMediaFilesRecursively(dir: string): string[] {
  const files: string[] = [];
  const items = fs.readdirSync(dir);

  for (const item of items) {
    const fullPath = path.join(dir, item);
    const stat = fs.statSync(fullPath);

    if (stat.isDirectory()) {
      files.push(...getMediaFilesRecursively(fullPath));
    } else {
      const ext = path.extname(item).toLowerCase();
      if (['.jpg', '.jpeg', '.png', '.gif', '.mp4', '.webm'].includes(ext)) {
        files.push(fullPath);
      }
    }
  }

  return files;
}

// Create a minimal Express app for testing
const app = express();

// Add the /api/media route
app.get('/api/media', (req, res) => {
  const directoryPath = req.query.directoryPath as string;

  if (!directoryPath) {
    return res.status(400).json({ error: 'Directory path is required' });
  }

  try {
    const files = getMediaFilesRecursively(directoryPath);
    res.json({ files });
  } catch (error) {
    res.status(500).json({ error: 'Failed to read directory' });
  }
});

// Mock fs module
jest.mock('fs', () => ({
  readdirSync: jest.fn(),
  statSync: jest.fn(),
}));

describe('GET /api/media', () => {
  beforeEach(() => {
    jest.clearAllMocks();
  });

  it('should return media files from a directory', () => {
    const mockFiles = ['image1.jpg', 'video1.mp4'];
    const mockStats = {
      isDirectory: () => false,
    };

    (fs.readdirSync as jest.Mock).mockReturnValue(mockFiles);
    (fs.statSync as jest.Mock).mockReturnValue(mockStats);

    return request(app)
      .get('/api/media?directoryPath=/test')
      .expect(200)
      .expect((res) => {
        expect(res.body.files).toHaveLength(2);
        expect(res.body.files).toContain(path.join('/test', 'image1.jpg'));
        expect(res.body.files).toContain(path.join('/test', 'video1.mp4'));
      });
  });

  it('should handle subdirectories', () => {
    const mockFiles = ['subdir'];
    const mockSubdirFiles = ['image2.jpg'];
    const mockStats = {
      isDirectory: () => true,
    };
    const mockFileStats = {
      isDirectory: () => false,
    };

    (fs.readdirSync as jest.Mock)
      .mockReturnValueOnce(mockFiles)
      .mockReturnValueOnce(mockSubdirFiles);
    (fs.statSync as jest.Mock)
      .mockReturnValueOnce(mockStats)
      .mockReturnValueOnce(mockFileStats);

    return request(app)
      .get('/api/media?directoryPath=/test')
      .expect(200)
      .expect((res) => {
        expect(res.body.files).toHaveLength(1);
        expect(res.body.files).toContain(path.join('/test', 'subdir', 'image2.jpg'));
      });
  });

  it('should return empty array for empty directory', () => {
    (fs.readdirSync as jest.Mock).mockReturnValue([]);

    return request(app)
      .get('/api/media?directoryPath=/empty')
      .expect(200)
      .expect((res) => {
        expect(res.body.files).toHaveLength(0);
      });
  });

  it('should handle non-existent path', () => {
    (fs.readdirSync as jest.Mock).mockImplementation(() => {
      throw new Error('ENOENT');
    });

    return request(app)
      .get('/api/media?directoryPath=/nonexistent')
      .expect(500)
      .expect((res) => {
        expect(res.body.error).toBe('Failed to read directory');
      });
  });

  it('should handle file path instead of directory', () => {
    const mockStats = {
      isDirectory: () => false,
    };

    (fs.statSync as jest.Mock).mockReturnValue(mockStats);

    return request(app)
      .get('/api/media?directoryPath=/test/file.txt')
      .expect(500)
      .expect((res) => {
        expect(res.body.error).toBe('Failed to read directory');
      });
  });
});
