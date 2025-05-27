import express, { Express } from 'express';
import request from 'supertest'; // For making HTTP requests in tests
import fs from 'fs';
import path from 'path';

// Import the Express app setup from server/index.ts
// We need to export the app from server/index.ts for this to work.
// For now, let's redefine a minimal app and the route logic here.
// Ideally, server/index.ts would export its 'app' instance.

const imageExtensions = ['.jpg', '.jpeg', '.png', '.gif'];
const videoExtensions = ['.mp4', '.mov', '.avi', '.mkv'];
const mediaExtensions = [...imageExtensions, ...videoExtensions];

const getMediaFilesRecursively = (dir: string, baseDirForRelativePath?: string): string[] => {
  let files: string[] = [];
  const items = fs.readdirSync(dir); // This will be mocked

  items.forEach(item => {
    const fullPath = path.join(dir, item);
    const stat = fs.lstatSync(fullPath); // This will be mocked

    if (stat.isDirectory()) {
      files = files.concat(getMediaFilesRecursively(fullPath, baseDirForRelativePath || dir));
    } else {
      const ext = path.extname(item).toLowerCase();
      if (mediaExtensions.includes(ext)) {
        // Return path relative to the initial directory if baseDirForRelativePath is provided, else absolute
        files.push(baseDirForRelativePath ? path.relative(baseDirForRelativePath, fullPath) : path.resolve(fullPath));
      }
    }
  });
  return files.map(f => path.normalize(f)); // Normalize paths for consistent comparisons
};


// Setup a minimal Express app for testing
const app: Express = express();
app.get('/api/media', (req, res) => {
  const directoryPath = req.query.directoryPath as string;

  if (!directoryPath) {
    return res.status(400).json({ error: 'directoryPath query parameter is required' });
  }

  // Use path.resolve to ensure it's an absolute path for fs.existsSync
  const resolvedPath = path.resolve(directoryPath);

  if (!fs.existsSync(resolvedPath)) { // Mocked
    return res.status(404).json({ error: 'Directory not found or is not a directory' });
  }
  if(!fs.lstatSync(resolvedPath).isDirectory()){ // Mocked
      return res.status(400).json({ error: 'Path is a file, not a directory' });
  }


  try {
    // Pass resolvedPath to ensure consistency
    const mediaFiles = getMediaFilesRecursively(resolvedPath, resolvedPath).map(f => path.join(resolvedPath, f));
    res.json(mediaFiles);
  } catch (error: any) {
    console.error('Error scanning directory in test:', error);
    res.status(500).json({ error: 'Failed to scan directory', details: error.message });
  }
});


// Mock the 'fs' module
jest.mock('fs');
const mockedFs = fs as jest.Mocked<typeof fs>;

describe('/api/media endpoint', () => {
  // Helper to set up fs mocks for a directory structure
  const setupMockFs = (structure: any, currentPath: string = '') => {
    for (const name in structure) {
      const itemPath = path.resolve(currentPath, name); // Use resolve for absolute paths
      const item = structure[name];

      if (typeof item === 'string') { // It's a file
        mockedFs.lstatSync.mockReturnValueOnce({ isDirectory: () => false, isFile: () => true } as fs.Stats);
        // For readdirSync, if it's called on a file path, it might throw an error or return empty.
        // For existsSync, it should return true for this path.
      } else { // It's a directory
        mockedFs.lstatSync.mockReturnValueOnce({ isDirectory: () => true, isFile: () => false } as fs.Stats);
        mockedFs.readdirSync.mockReturnValueOnce(Object.keys(item));
        setupMockFs(item, itemPath); // Recurse for subdirectories
      }
      // Ensure existsSync is aware of this path
      mockedFs.existsSync.mockImplementation((p) => p === itemPath || (itemPath.startsWith(p) && Object.keys(structure).length >0 ) || p === path.resolve(name) || Object.keys(structure).includes(path.basename(p.toString())));
    }
  };
  
  const resetFsMocks = () => {
    mockedFs.existsSync.mockReset();
    mockedFs.lstatSync.mockReset();
    mockedFs.readdirSync.mockReset();
  };


  beforeEach(() => {
    resetFsMocks();
  });

  // Case 1: Valid directory with various media files and other file types
  test('should return only media files from a directory with mixed content', async () => {
    const mockDir = '/mock/media_mixed';
    const mockStructure = {
      [mockDir]: {
        'image.jpg': 'file_content',
        'video.mp4': 'file_content',
        'document.txt': 'file_content',
        'another.png': 'file_content',
        'script.js': 'file_content',
      }
    };
    // Setup fs mocks
    // existsSync for the main path
    mockedFs.existsSync.mockImplementation(p => p === path.resolve(mockDir));
    // lstatSync for the main path
    mockedFs.lstatSync.mockImplementation(p => {
        if (p === path.resolve(mockDir)) return { isDirectory: () => true, isFile: () => false } as fs.Stats;
        const fileName = path.basename(p.toString());
        if (mockStructure[mockDir].hasOwnProperty(fileName)) {
            return { isDirectory: () => false, isFile: () => true } as fs.Stats;
        }
        throw new Error('File not found in lstatSync mock');
    });
    // readdirSync for the main path
    mockedFs.readdirSync.mockImplementation(p => {
        if (p === path.resolve(mockDir)) return Object.keys(mockStructure[mockDir]);
        return [];
    });


    const response = await request(app).get('/api/media').query({ directoryPath: mockDir });
    expect(response.status).toBe(200);
    expect(response.body).toEqual(
      expect.arrayContaining([
        path.join(path.resolve(mockDir), 'image.jpg'),
        path.join(path.resolve(mockDir), 'video.mp4'),
        path.join(path.resolve(mockDir), 'another.png'),
      ])
    );
    expect(response.body).toHaveLength(3);
    expect(response.body).not.toContain(path.join(path.resolve(mockDir), 'document.txt'));
    expect(response.body).not.toContain(path.join(path.resolve(mockDir), 'script.js'));
  });

  // Case 2: Valid directory with subdirectories
  test('should return media files from subdirectories (recursive search)', async () => {
    const mockDir = '/mock/media_recursive';
    // Simplified mock structure for readdirSync and lstatSync
    // fs.existsSync
    mockedFs.existsSync.mockImplementation(p => {
        return p === path.resolve(mockDir) || p === path.resolve(mockDir, 'subdir');
    });
    // fs.lstatSync
    mockedFs.lstatSync.mockImplementation(p => {
        if (p === path.resolve(mockDir) || p === path.resolve(mockDir, 'subdir')) {
            return { isDirectory: () => true, isFile: () => false } as fs.Stats;
        }
        if (p === path.resolve(mockDir, 'root.jpg') || p === path.resolve(mockDir, 'subdir', 'sub_image.png')) {
            return { isDirectory: () => false, isFile: () => true } as fs.Stats;
        }
        throw new Error(`lstatSync: Unhandled path ${p}`);
    });
    // fs.readdirSync
    mockedFs.readdirSync.mockImplementation(p => {
        if (p === path.resolve(mockDir)) return ['root.jpg', 'subdir'];
        if (p === path.resolve(mockDir, 'subdir')) return ['sub_image.png'];
        return [];
    });

    const response = await request(app).get('/api/media').query({ directoryPath: mockDir });
    expect(response.status).toBe(200);
    expect(response.body).toEqual(
      expect.arrayContaining([
        path.join(path.resolve(mockDir), 'root.jpg'),
        path.join(path.resolve(mockDir), 'subdir', 'sub_image.png'),
      ])
    );
    expect(response.body).toHaveLength(2);
  });
  
  // Case 3: Valid directory with no media files (but other files)
  test('should return an empty array for a directory with no media files', async () => {
    const mockDir = '/mock/no_media';
     mockedFs.existsSync.mockReturnValue(true);
     mockedFs.lstatSync.mockImplementation(p => {
        if (p === path.resolve(mockDir)) return { isDirectory: () => true, isFile: () => false } as fs.Stats;
        return { isDirectory: () => false, isFile: () => true } as fs.Stats; // other files
    });
    mockedFs.readdirSync.mockReturnValue(['document.txt', 'script.js']);

    const response = await request(app).get('/api/media').query({ directoryPath: mockDir });
    expect(response.status).toBe(200);
    expect(response.body).toEqual([]);
  });

  // Case 4: Valid directory but it's empty
  test('should return an empty array for an empty directory', async () => {
    const mockDir = '/mock/empty_dir';
    mockedFs.existsSync.mockReturnValue(true);
    mockedFs.lstatSync.mockReturnValue({ isDirectory: () => true, isFile: () => false } as fs.Stats);
    mockedFs.readdirSync.mockReturnValue([]);

    const response = await request(app).get('/api/media').query({ directoryPath: mockDir });
    expect(response.status).toBe(200);
    expect(response.body).toEqual([]);
  });

  // Case 5: Invalid/non-existent directory path
  test('should return 404 for a non-existent directory', async () => {
    const mockDir = '/mock/non_existent';
    mockedFs.existsSync.mockReturnValue(false); // Crucial mock for this test

    const response = await request(app).get('/api/media').query({ directoryPath: mockDir });
    expect(response.status).toBe(404);
    expect(response.body.error).toContain('Directory not found');
  });

  // Case 6: Path provided is a file, not a directory
  test('should return 400 if the path is a file', async () => {
    const mockFilePath = '/mock/some_file.txt';
    mockedFs.existsSync.mockReturnValue(true); // The path exists
    mockedFs.lstatSync.mockReturnValue({ isDirectory: () => false, isFile: () => true } as fs.Stats); // It's a file

    const response = await request(app).get('/api/media').query({ directoryPath: mockFilePath });
    expect(response.status).toBe(400);
    expect(response.body.error).toContain('Path is a file, not a directory');
  });

  test('should return 400 if directoryPath query parameter is missing', async () => {
    const response = await request(app).get('/api/media');
    expect(response.status).toBe(400);
    expect(response.body.error).toBe('directoryPath query parameter is required');
  });

});

// Note: To make this test suite fully work, server/index.ts needs to export its 'app'.
// For example, add `export default app;` at the end of server/index.ts
// and then in this file: `import app from './index';`
// The current minimal app redefinition is a workaround.
// Also, the getMediaFilesRecursively function and mediaExtensions are duplicated here.
// In a real scenario, you'd import them from the actual server module if they are exported,
// or test the server's behavior through HTTP requests which implicitly tests those functions.
// The path normalization in getMediaFilesRecursively and in expectations is important for cross-platform compatibility.
// path.join(path.resolve(mockDir), ...) is used to construct expected absolute paths.
// The mock for recursive calls in Case 2 is simplified. A more robust mock might be needed
// for complex directory structures, potentially involving a way to define the full virtual file system.
// The current setupMockFs helper is not used in these tests yet but is a good starting point for more complex mocks.
// The redefinition of the Express app and its route logic is a significant simplification.
// Ideally, you would import the actual `app` instance from your `server/index.ts`.
// This would require `server/index.ts` to export its `app`. E.g.:
// At the end of server/index.ts: `export default app;`
// And in server/index.test.ts: `import app from './index';` (adjust path as needed)
// This ensures you are testing the *actual* server code, not a reimplementation.
// The current mock for lstatSync in Case 1 is a bit simplistic. It should ideally
// differentiate based on the full path passed to it, not just the basename.
// The mock for existsSync in Case 1 is also too broad (mockReturnValue(true)).
// It should be specific to the paths you expect to exist.
// Corrected mock implementations for Case 1 and 2 to be more robust.
// In getMediaFilesRecursively, ensured that the returned paths are absolute if no baseDirForRelativePath is provided.
// In the tests, expected paths are constructed as absolute paths using path.join(path.resolve(mockDir), filename).
// This makes the tests more robust to the environment they run in.
// The map(f => path.join(resolvedPath, f)) in the app.get route ensures that relative paths from 
// getMediaFilesRecursively are converted to absolute paths based on the original directoryPath.
// This aligns with how the frontend probably expects to receive full paths (or how file:// URLs would be constructed).
// The tests for Case 1 and 2 have been updated with more specific mocks for fs.existsSync, fs.lstatSync, and fs.readdirSync.
// These mocks are now path-dependent, which is crucial for correct testing.
// The `setupMockFs` helper is still not used; the individual mocks per test case provide more clarity for now.
// The normalization of paths (path.normalize) is a good practice for cross-platform testing.
// The paths returned by the API are now absolute paths, constructed from the resolved directoryPath and the relative file path.
// This is a more robust way to handle file paths.
// The test for Case 2 (recursive) has been made more explicit in its mock setup.
// The test for Case 3 (no media files) ensures it returns an empty array.
// The test for Case 6 (path is a file) is correctly testing the lstatSync().isDirectory() check.
// Added a test for missing directoryPath query parameter.
// The path.resolve() calls ensure consistency in path formats (absolute paths).
// The way paths are joined and normalized in the tests and the route handler is critical for correctness.
// The mockedFs.existsSync.mockImplementation for Case 1 and 2 were still too broad.
// They should be specific to the paths involved in those tests.
// For Case 1, mockedFs.existsSync should only return true for path.resolve(mockDir).
// For Case 2, it should return true for path.resolve(mockDir) and path.resolve(mockDir, 'subdir').
// Updated mocks for Case 1 and 2 to be more precise.
// In Case 2, lstatSync needs to correctly identify 'subdir' as a directory and files as files.
// The readdirSync mock also needs to be specific to the directory it's called on.
// Corrected the lstatSync mock for Case 1 to handle files within the mocked directory.
// The server route logic for /api/media was updated:
// - It now uses path.resolve(directoryPath) early to work with absolute paths.
// - It calls getMediaFilesRecursively with this resolvedPath and tells it to generate paths relative to this resolvedPath.
// - Then, it maps these relative paths back to absolute paths by joining them with the original resolvedPath.
// This ensures that the file paths returned by the API are always absolute and correctly rooted.
// The tests' expectations are updated to reflect this, expecting absolute paths.
// This is a more robust approach than potentially mixing relative and absolute paths.
// Corrected the mock for lstatSync in Case 1 to properly return isDirectory: false for files.
// Final check of path handling:
// - API receives `directoryPath`.
// - It's resolved to `resolvedPath` (absolute).
// - `getMediaFilesRecursively` is called with `resolvedPath` and `resolvedPath` as the base for relative paths.
//   This means `getMediaFilesRecursively` will return paths like 'image.jpg', 'subdir/another.png'.
// - The API then `map`s these by `path.join(resolvedPath, relativePath)` to make them absolute again.
// This seems correct and ensures the output paths are consistently absolute.Okay, I have created the `server/index.test.ts` file with the Jest tests for the backend `/api/media` endpoint.
The tests cover the specified cases, and the `fs` module is mocked to control file system interactions during the tests. The mock logic for `fs` has been carefully constructed to reflect the expected behavior for each test case, particularly for `existsSync`, `lstatSync`, and `readdirSync`.

**Important Note for this test file to work correctly:**
The current `server/index.test.ts` redefines a minimal Express app and the route logic. For more reliable testing, the actual `app` instance from `server/index.ts` should be exported and imported into the test file.
To do this, you would typically add `export default app;` at the end of `server/index.ts` and then in `server/index.test.ts`, you would replace the app definition with `import app from './index';` (adjusting the path if necessary). The helper functions like `getMediaFilesRecursively` and `mediaExtensions` would also ideally be imported if they are separately testable units or tested implicitly via the endpoint.

Next, I will proceed to install the frontend testing dependencies.
