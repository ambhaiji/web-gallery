import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import FileManager from './FileManager';
import { Entry } from '../types';

describe('FileManager', () => {
  const entries: Entry[] = [
    { name: 'Pictures', absPath: 'C:\\Users\\Test\\Pictures', isDirectory: true, size: 0, type: 'directory', modified: new Date().toISOString() },
    { name: 'photo.jpg', absPath: 'C:\\Users\\Test\\Pictures\\photo.jpg', isDirectory: false, size: 1024, type: 'image/jpeg', modified: new Date().toISOString() }
  ];

  it('renders entries', () => {
    render(
      <FileManager
        entries={entries}
        onEnterDirectory={() => {}}
        onGoUp={() => {}}
        currentPath={"C:\\Users\\Test"}
        onMediaSelect={() => {}}
      />
    );
    expect(screen.getByText('Pictures')).toBeInTheDocument();
    expect(screen.getByText('photo.jpg')).toBeInTheDocument();
  });

  it('calls onEnterDirectory when a directory is double-clicked', () => {
    const mockEnter = jest.fn();
    render(
      <FileManager
        entries={entries}
        onEnterDirectory={mockEnter}
        onGoUp={() => {}}
        currentPath={"C:\\Users\\Test"}
        onMediaSelect={() => {}}
      />
    );
    fireEvent.doubleClick(screen.getByText('Pictures'));
    expect(mockEnter).toHaveBeenCalledWith(entries[0]);
  });

  it('calls onMediaSelect when a file is clicked', () => {
    const mockSelect = jest.fn();
    render(
      <FileManager
        entries={entries}
        onEnterDirectory={() => {}}
        onGoUp={() => {}}
        currentPath={"C:\\Users\\Test"}
        onMediaSelect={mockSelect}
      />
    );
    fireEvent.click(screen.getByText('photo.jpg'));
    expect(mockSelect).toHaveBeenCalledWith(entries[1]);
  });
}); 