import React, { useEffect, useState } from 'react';
import FileManager from './components/FileManager';
import MediaViewer from './components/MediaViewer';
import Breadcrumbs from './components/Breadcrumbs';
import { getParentPath } from './utils/path-utils';
import MediaGrid from './components/MediaGrid';
import Lightbox from './components/Lightbox';
import './App.css';
import Fuse from 'fuse.js';
import { Entry } from './types';

// Set this to your server's LAN IP if accessing from other devices!
//const API_URL = 'http://localhost:3001';

const API_URL = `http://${window.location.hostname}:3001`;

interface MediaGridProps {
  files: Entry[];
  selectedFile: Entry | null;
  onSelect: (file: Entry) => void;
  onEnterDirectory: (dir: Entry) => void;
  searchTerm?: string;
  onPlayMedia: (mediaElement: HTMLMediaElement | null) => void;
  currentlyPlayingMedia: HTMLMediaElement | null;
}

const App: React.FC = () => {
  const [currentPath, setCurrentPath] = useState<string>('/');
  const [entries, setEntries] = useState<Entry[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [selectedMedia, setSelectedMedia] = useState<Entry | null>(null);
  const [dark, setDark] = useState(false);
  const [lightboxOpen, setLightboxOpen] = useState(false);
  const [search, setSearch] = useState('');
  const [fuse, setFuse] = useState<Fuse<Entry> | null>(null);
  const [currentlyPlayingMedia, setCurrentlyPlayingMedia] = useState<HTMLMediaElement | null>(null);

  useEffect(() => {
    document.body.classList.toggle('dark-theme', dark);
  }, [dark]);

  const fetchEntries = async (pathArg: string) => {
    setError(null);
    setLoading(true);
    try {
      const response = await fetch(`${API_URL}/api/list?path=${encodeURIComponent(pathArg)}`);
      const data = await response.json();
      if (data.error) {
        setError(data.error);
        setEntries([]);
      } else {
        setEntries(data.entries);
        setCurrentPath(data.path);
      }
    } catch (err) {
      setError('Failed to load directory');
      setEntries([]);
    }
      setLoading(false);
  };

  const handleNavigate = (newPath: string) => {
    fetchEntries(newPath);
    setSelectedMedia(null); // Clear selection when navigating
  };

  useEffect(() => {
    fetchEntries('/');
  }, []);

  useEffect(() => {
    // Initialize Fuse.js when entries change
    if (entries.length > 0) {
      setFuse(new Fuse(entries, {
        keys: ['name', 'type', 'modified'],
        includeScore: true,
        threshold: 0.4,
        minMatchCharLength: 2
      }));
    }
  }, [entries]);

  // Go into folder/drive
  const enterDirectory = (entry: Entry) => {
    fetchEntries(entry.absPath);
  };

  // Go up to parent (drive or root)
  const goUp = () => {
    const parent = getParentPath(currentPath);
    handleNavigate(parent);
  };

  // Render media previews
  const renderPreview = (entry: Entry) => {
    const ext = entry.name.split('.').pop()?.toLowerCase();
    if (['jpg', 'jpeg', 'png', 'gif', 'bmp', 'webp'].includes(ext || '')) {
      return (
        <img
          src={`${API_URL}/api/file?path=${encodeURIComponent(entry.absPath)}`}
          alt={entry.name}
          style={{ width: 100, height: 100, objectFit: 'cover' }}
        />
      );
    }
    if (['mp4', 'webm', 'mov'].includes(ext || '')) {
      return (
        <video
          src={`${API_URL}/api/file?path=${encodeURIComponent(entry.absPath)}`}
          width={100}
          height={100}
          controls
        />
      );
    }
    if (['mp3', 'wav'].includes(ext || '')) {
      return (
        <audio
          src={`${API_URL}/api/file?path=${encodeURIComponent(entry.absPath)}`}
          controls
        />
      );
    }
    return null;
  };

  // Show a "Go Up" button unless at "/"
  const canGoUp = currentPath !== '/' && currentPath !== '';

  // Open lightbox when a media is selected
  useEffect(() => {
    setLightboxOpen(!!selectedMedia);
  }, [selectedMedia]);

  // Find index of selected media for navigation
  const mediaFiles = entries.filter(e => !e.isDirectory);
  const selectedIndex = selectedMedia ? mediaFiles.findIndex(e => e.absPath === selectedMedia.absPath) : -1;
  const handlePrev = () => {
    if (selectedIndex > 0) setSelectedMedia(mediaFiles[selectedIndex - 1]);
  };
  const handleNext = () => {
    if (selectedIndex < mediaFiles.length - 1) setSelectedMedia(mediaFiles[selectedIndex + 1]);
  };

  // Filtered entries for gallery
  const filteredEntries = search && fuse
    ? fuse.search(search).map((result: { item: Entry }) => result.item)
    : entries;

  return (
    <div className="app-root">
      <aside className="sidebar">
        <div className="sidebar-header">Media Gallery</div>
        <button
          className="theme-toggle-btn"
          onClick={() => setDark(d => !d)}
          aria-label="Toggle dark mode"
        >
          {dark ? '🌙 Dark' : '☀️ Light'}
        </button>
        {/* Future: Favorites, Recent, Quick Links */}
      </aside>
      <div className="main-content">
        <header className="main-header">
          <Breadcrumbs path={currentPath} onNavigate={handleNavigate} />
          <input
            className="search-input"
            type="text"
            placeholder="Search files..."
            value={search}
            onChange={e => setSearch(e.target.value)}
            aria-label="Search files"
          />
      </header>
        <div className="main-body">
          <div className="gallery-panel">
            {error && <div className="error-message">{error}</div>}
            {loading ? (
              <div className="loading-spinner"></div>
            ) : (
              <MediaGrid
                files={filteredEntries}
                selectedFile={selectedMedia}
                onSelect={(file: Entry) =>
                  setSelectedMedia(prev => (prev?.absPath === file.absPath ? null : file))
                }
                onEnterDirectory={enterDirectory}
                searchTerm={search}
                onPlayMedia={setCurrentlyPlayingMedia}
                currentlyPlayingMedia={currentlyPlayingMedia}
              />
            )}
          </div>
          {/* Removed viewer-panel as it's redundant with Lightbox */}
          {lightboxOpen && selectedMedia && (
            <Lightbox
              media={selectedMedia}
              onClose={() => {
                setLightboxOpen(false);
                setSelectedMedia(null); // ← This clears selection when Lightbox closes
              }}
              onPrev={selectedIndex > 0 ? handlePrev : undefined}
              onNext={selectedIndex < mediaFiles.length - 1 ? handleNext : undefined}
              onPlayMedia={setCurrentlyPlayingMedia}
              currentlyPlayingMedia={currentlyPlayingMedia}
            />
          )}
        </div>
      </div>
    </div>
  );
};

export default App;
