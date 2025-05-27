import React from 'react';
import MediaItem from './MediaItem';
import './MediaGrid.css'; // Import the CSS file

interface MediaGridProps {
  filePaths: string[];
}

const MediaGrid: React.FC<MediaGridProps> = ({ filePaths }) => {
  if (!filePaths || filePaths.length === 0) {
    // The "No media files to display" message styling will be handled by App.tsx or its CSS
    // to keep MediaGrid focused on displaying the grid itself.
    // App.tsx already has logic for different messages based on state.
    return null; 
  }

  return (
    <div className="media-grid">
      {filePaths.map((filePath) => (
        // Each MediaItem will be wrapped by the CSS column flow naturally.
        // Adding a wrapper div for each item if specific per-item styling within the column is needed.
        <div key={filePath} className="media-grid-item-wrapper">
          <MediaItem filePath={filePath} />
        </div>
      ))}
    </div>
  );
};

export default MediaGrid;
