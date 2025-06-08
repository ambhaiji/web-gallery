import React from 'react';
import { Entry } from '../types';
import { getFileIcon, isImage } from '../utils/file-icons';
import './FileManager.css';

interface FileManagerProps {
  entries: Entry[];
  onEnterDirectory: (entry: Entry) => void;
  onGoUp: () => void;
  currentPath: string;
  onMediaSelect: (entry: Entry) => void;
}

const FileManager: React.FC<FileManagerProps> = ({ entries, onEnterDirectory, onGoUp, currentPath, onMediaSelect }) => {
  const handleEntryClick = (entry: Entry) => {
    if (entry.isDirectory) {
      onEnterDirectory(entry);
    } else {
      onMediaSelect(entry);
    }
  };

  return (
    <div className="file-manager">
      <div className="navigation">
        <button onClick={onGoUp} className="up-button" disabled={currentPath === '/'}>
          Up
        </button>
        <span className="current-path">{currentPath}</span>
      </div>
      <div className="entry-list">
        {entries.map(entry => (
          <div 
            key={entry.absPath} 
            className="entry-item" 
            onClick={() => handleEntryClick(entry)}
            onDoubleClick={() => entry.isDirectory && onEnterDirectory(entry)}
          >
            <img 
              src={isImage(entry.name) ? `/api/thumbnail?path=${encodeURIComponent(entry.absPath)}&size=40` : getFileIcon(entry.name)} 
              alt={entry.name} 
              className="entry-icon" 
            />
            <span className="entry-name">{entry.name}</span>
          </div>
        ))}
      </div>
    </div>
  );
};

export default FileManager; 