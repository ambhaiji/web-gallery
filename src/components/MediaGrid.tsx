import React, { useState, useEffect } from 'react';
import MediaItem from './MediaItem';
import './MediaGrid.css'; // Import the CSS file

interface MediaGridProps {
  files: File[];
}

const ITEMS_PER_PAGE = 25;

const MediaGrid: React.FC<MediaGridProps> = ({ files }) => {
  const [visibleFiles, setVisibleFiles] = useState<File[]>([]);
  const [page, setPage] = useState(1);
  const [hasMore, setHasMore] = useState(true);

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
    <div className="media-grid" data-testid="media-grid">
      {visibleFiles.map((file, index) => (
        <div key={`${file.name}-${index}`} className="media-item">
          <MediaItem file={file} />
        </div>
      ))}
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
