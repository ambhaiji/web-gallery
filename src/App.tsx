import React, { useState, useEffect } from 'react';
import MediaGrid from './components/MediaGrid';
import './App.css'; // Import App specific styles

const ITEMS_PER_PAGE = 10; // Number of items to load at a time

const App: React.FC = () => {
  const [allMediaFiles, setAllMediaFiles] = useState<string[]>([]);
  const [displayedMediaFiles, setDisplayedMediaFiles] = useState<string[]>([]);
  const [loading, setLoading] = useState<boolean>(false);
  const [error, setError] = useState<string | null>(null); // For actual errors
  const [infoMessage, setInfoMessage] = useState<string | null>(null); // For non-error info
  const [directoryPath, setDirectoryPath] = useState<string>('');
  const [currentPage, setCurrentPage] = useState<number>(1);
  const [hasMore, setHasMore] = useState<boolean>(false);
  const [searchAttempted, setSearchAttempted] = useState<boolean>(false); // Track if a search has been made

  const fetchMedia = async (dirPath: string) => {
    if (!dirPath.trim()) {
      setError("Directory path cannot be empty. Please enter a valid path.");
      setInfoMessage(null);
      setAllMediaFiles([]);
      setDisplayedMediaFiles([]);
      return;
    }
    setLoading(true);
    setError(null);
    setInfoMessage(null);
    setAllMediaFiles([]);
    setDisplayedMediaFiles([]);
    setCurrentPage(1);
    setHasMore(false);
    setSearchAttempted(true);

    try {
      const response = await fetch(`/api/media?directoryPath=${encodeURIComponent(dirPath)}`);
      if (!response.ok) {
        const errorData = await response.json();
        if (response.status === 400) {
          throw new Error(`Invalid request: ${errorData.error || 'Please check the directory path format and ensure it is an absolute path.'}`);
        } else if (response.status === 404) {
          throw new Error(`Directory not found: "${dirPath}". ${errorData.error || 'Please ensure the path is correct and the server has access permissions.'}`);
        } else {
          throw new Error(errorData.error || `Server error (status ${response.status}). Please try again later or check server logs.`);
        }
      }
      const data: string[] = await response.json();
      setAllMediaFiles(data);
      if (data.length === 0) {
        setInfoMessage('No media files (images or videos) found in the specified directory.');
      } else {
        setInfoMessage(`Successfully loaded ${data.length} media file(s). Showing the first ${Math.min(data.length, ITEMS_PER_PAGE)}.`);
        setDisplayedMediaFiles(data.slice(0, ITEMS_PER_PAGE));
        setHasMore(data.length > ITEMS_PER_PAGE);
      }
    } catch (e: any) {
      console.error("Failed to fetch media:", e);
      setError(e.message || 'An unexpected error occurred while fetching media files. Check console or server logs.');
      setAllMediaFiles([]);
      setDisplayedMediaFiles([]);
    } finally {
      setLoading(false);
    }
  };

  const handleDirectorySubmit = (event: React.FormEvent) => {
    event.preventDefault();
    // Validation for empty path is now inside fetchMedia, but can also be here for immediate UI feedback
    if (!directoryPath.trim()) {
        setError("Please enter a directory path before clicking 'Load Media'.");
        setInfoMessage(null); // Clear any previous info message
        setSearchAttempted(true); // To hide initial welcome message
        return;
    }
    fetchMedia(directoryPath);
  };

  const loadMoreMedia = () => {
    const nextPage = currentPage + 1;
    const nextItems = allMediaFiles.slice(0, nextPage * ITEMS_PER_PAGE);
    setDisplayedMediaFiles(nextItems);
    setCurrentPage(nextPage);
    setHasMore(allMediaFiles.length > nextItems.length);
    // Optional: Update info message upon loading more
    // setInfoMessage(`Showing ${nextItems.length} of ${allMediaFiles.length} media files.`);
  };

  // Determine message type for styling
  let statusMessageType: 'loading' | 'error' | 'info' | null = null;
  let statusMessageText: string | null = null;

  if (loading) {
    statusMessageType = 'loading';
    statusMessageText = 'Loading media, please wait...';
  } else if (error) {
    statusMessageType = 'error';
    statusMessageText = error;
  } else if (infoMessage) {
    statusMessageType = 'info'; // Could be success or just info like "no files found"
    statusMessageText = infoMessage;
  } else if (!searchAttempted) { // Only show welcome message if no search has been tried
    statusMessageType = 'info';
    statusMessageText = 'Welcome! Please enter an absolute directory path above and click "Load Media" to view your images and videos.';
  }


  return (
    <div className="app-container">
      <header className="app-header">
        <h1>Media Gallery</h1>
        <form onSubmit={handleDirectorySubmit} className="directory-form">
          <input
            type="text"
            value={directoryPath}
            onChange={(e) => {
                setDirectoryPath(e.target.value);
                if (searchAttempted && !e.target.value.trim()) { // Clear error if user starts typing after an empty path error
                    setError(null);
                }
            }}
            placeholder="Enter absolute directory path"
            className="directory-input"
            aria-label="Directory Path"
          />
          <button
            type="submit"
            disabled={loading}
            className="load-media-button"
          >
            {loading ? 'Loading...' : 'Load Media'}
          </button>
        </form>
      </header>
      <main className="app-main">
        {statusMessageText && (
          <p className={`status-message ${statusMessageType || ''}`}>
            {statusMessageText}
            {statusMessageType === 'info' && !searchAttempted && ( // Show example only on initial welcome
                 <><br/><small>(Example for local server: <code>/Users/yourname/Pictures</code> or on Windows <code>C:\\Users\\yourname\\Pictures</code>)</small></>
            )}
          </p>
        )}

        <MediaGrid filePaths={displayedMediaFiles} />

        {!loading && !error && hasMore && (
          <div className="load-more-container">
            <button
              onClick={loadMoreMedia}
              className="load-more-button"
            >
              Load More ({allMediaFiles.length - displayedMediaFiles.length} remaining)
            </button>
          </div>
        )}
      </main>
      <footer className="app-footer">
        <p>&copy; {new Date().getFullYear()} Web Gallery App. For demonstration purposes.</p>
      </footer>
    </div>
  );
};

export default App;
