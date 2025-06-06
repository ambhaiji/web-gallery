import React, { useState } from 'react';
import MediaGrid from './components/MediaGrid';
import './App.css'; // Import App specific styles

// Add type declarations for the File System Access API
declare global {
  interface Window {
    showDirectoryPicker(): Promise<DirectoryHandle>;
  }
}

interface FileHandle {
  kind: 'file';
  name: string;
  getFile(): Promise<File>;
}

interface DirectoryHandle {
  kind: 'directory';
  name: string;
  values(): AsyncIterableIterator<FileHandle | DirectoryHandle>;
}

const App: React.FC = () => {
  const [mediaFiles, setMediaFiles] = useState<File[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [isLoading, setIsLoading] = useState(false);

  const handleDirectorySelect = async () => {
    if (!('showDirectoryPicker' in window)) {
      setError('Your browser does not support the File System Access API. Please use a modern browser like Chrome or Edge.');
      return;
    }

    try {
      setIsLoading(true);
      setError(null);
      const directoryHandle = await window.showDirectoryPicker();
      const files: File[] = [];

      // Recursively get all files from the directory
      async function getAllFiles(handle: DirectoryHandle) {
        for await (const entry of handle.values()) {
          if (entry.kind === 'file') {
            const file = await entry.getFile();
            if (file.type.startsWith('image/') || file.type.startsWith('video/')) {
              files.push(file);
            }
          } else if (entry.kind === 'directory') {
            await getAllFiles(entry);
          }
        }
      }

      await getAllFiles(directoryHandle);
      setMediaFiles(files);
      
      if (files.length === 0) {
        setError('No media files (images or videos) found in the selected directory.');
      }
    } catch (err: any) {
      if (err.name === 'AbortError') {
        setError('Directory selection was cancelled.');
      } else {
        setError(err.message || 'An error occurred while accessing the directory.');
      }
    } finally {
      setIsLoading(false);
    }
  };

  return (
    <div className="App">
      <header className="App-header">
        <h1>Local Media Gallery</h1>
        <button 
          onClick={handleDirectorySelect}
          disabled={isLoading}
          className="load-button"
        >
          {isLoading ? 'Loading...' : 'Select Directory'}
        </button>
      </header>

      <main>
        {error && <div className="error-message">{error}</div>}
        {!error && mediaFiles.length > 0 && (
          <div className="success-message">
            Successfully loaded {mediaFiles.length} media file(s)
          </div>
        )}
        <MediaGrid files={mediaFiles} />
      </main>
    </div>
  );
};

export default App;
