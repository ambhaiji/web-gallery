import React, { useEffect, useState } from 'react';

// Set this to your server's LAN IP if accessing from other devices!
//const API_URL = 'http://localhost:3001';

const API_URL = `http://${window.location.hostname}:3001`;
type Entry = {
  name: string;
  isDirectory: boolean;
  absPath: string;
};

function getParentPath(current: string) {
  // Windows drive root (e.g., C:\) should go to "/"
  if (/^[A-Z]:\\?$/i.test(current)) return '/';
  // Root is already at "/"
  if (current === '/' || current === '') return '';
  // Remove trailing slash if present
  let trimmed = current.replace(/[\\/]+$/, '');
  // Remove last segment
  const sep = trimmed.includes('\\') ? '\\' : '/';
  const parts = trimmed.split(sep);
  parts.pop();
  let parent = parts.join(sep);
  if (!parent || /^[A-Z]:$/i.test(parent)) parent += sep;
  return parent || '/';
}

const App: React.FC = () => {
  const [currentPath, setCurrentPath] = useState<string>('/');
  const [entries, setEntries] = useState<Entry[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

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

  useEffect(() => {
    fetchEntries('/');
  }, []);

  // Go into folder/drive
  const enterDirectory = (entry: Entry) => {
    fetchEntries(entry.absPath);
  };

  // Go up to parent (drive or root)
  const goUp = () => {
    const parent = getParentPath(currentPath);
    fetchEntries(parent);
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

  return (
    <div style={{ padding: 24 }}>
      <h1>Server Media Browser</h1>
      <div>Current path: <b>{currentPath}</b></div>
      <button onClick={goUp} disabled={!canGoUp || loading}>⬅️ Go Up</button>
      {loading && <div style={{ color: '#888' }}>Loading...</div>}
      {error && <div style={{ color: 'red' }}>{error}</div>}
      <div style={{ display: 'flex', flexWrap: 'wrap', marginTop: 24 }}>
        {entries.map(entry => (
          <div
            key={entry.absPath}
            style={{
              margin: 12,
              border: '1px solid #ccc',
              borderRadius: 8,
              padding: 8,
              width: 140,
              textAlign: 'center',
              cursor: entry.isDirectory ? 'pointer' : 'default'
            }}
            onClick={() => entry.isDirectory && enterDirectory(entry)}
          >
            {entry.isDirectory ? (
              <div style={{ fontSize: 32 }}>📁</div>
            ) : (
              renderPreview(entry)
            )}
            <div style={{ marginTop: 8 }}>{entry.name}</div>
          </div>
        ))}
      </div>
    </div>
  );
};

export default App;
