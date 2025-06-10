import React, { useState, useEffect } from 'react';
import MediaItem from './MediaItem';
import './MediaGrid.css'; // Import the CSS file
import { Entry } from '../types';

interface MediaGridProps {
  files: Entry[];
  selectedFile?: Entry | null;
  onSelect?: (file: Entry) => void;
  onEnterDirectory?: (dir: Entry) => void;
  searchTerm?: string;
  onPlayMedia: (mediaElement: HTMLMediaElement | null) => void;
  currentlyPlayingMedia: HTMLMediaElement | null;
}

const ITEMS_PER_PAGE = 25;

const MediaGrid: React.FC<MediaGridProps> = ({ files, selectedFile, onSelect, onEnterDirectory, searchTerm, onPlayMedia, currentlyPlayingMedia }) => {
  const [visibleFiles, setVisibleFiles] = useState<Entry[]>([]);
  const [page, setPage] = useState(1);
  const [hasMore, setHasMore] = useState(true);
  const [viewMode, setViewMode] = useState<'grid' | 'list'>('grid');

  useEffect(() => {
    // Reset state when files change
    setPage(1);
    setVisibleFiles(files.slice(0, ITEMS_PER_PAGE));
    setHasMore(files.length > ITEMS_PER_PAGE);
  }, [files]);

  const handleLoadMore = () => {
    const nextPage = page + 1;
    const start = 0;
    const end = nextPage * ITEMS_PER_PAGE;
    const newFiles = files.slice(start, end);
    setVisibleFiles(newFiles);
    setPage(nextPage);
    setHasMore(end < files.length);
  };

  if (!files || files.length === 0) {
    // The "No media files to display" message styling will be handled by App.tsx or its CSS
    // to keep MediaGrid focused on displaying the grid itself.
    // App.tsx already has logic for different messages based on state.
    return null; 
  }

  return (
    <div className="media-container">
      <div className="view-toggle">
        <button onClick={() => setViewMode('grid')} className={viewMode === 'grid' ? 'active' : ''}>
          Grid
        </button>
        <button onClick={() => setViewMode('list')} className={viewMode === 'list' ? 'active' : ''}>
          List
        </button>
      </div>
      <div className={`media-items ${viewMode}`}>
        {visibleFiles.map((file, index) => (
          <div
            key={file.absPath}
            className={`media-grid-item${selectedFile && selectedFile.absPath === file.absPath ? ' selected' : ''}`}
            onClick={() => file.isDirectory
              ? onEnterDirectory && onEnterDirectory(file)
              : onSelect && onSelect(file)
            }
          >
            <MediaItem 
              file={file} 
              viewMode={viewMode} 
              searchTerm={searchTerm}
              onPlayMedia={onPlayMedia}
              currentlyPlayingMedia={currentlyPlayingMedia}
            />
          </div>
        ))}
      </div>
      {hasMore && (
        <button 
          className="load-more-button" 
          onClick={handleLoadMore}
          data-testid="load-more-button"
        >
          Load More
        </button>
      )}
    </div>
  );
};

export default MediaGrid;
