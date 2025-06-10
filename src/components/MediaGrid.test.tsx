import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import '@testing-library/jest-dom';
import MediaGrid from './MediaGrid';
import { Entry } from '../types';

// Mock MediaItem component
jest.mock('./MediaItem', () => {
  return function MockMediaItem({ file }: { file: { name: string; absPath: string; isDirectory: boolean } }) {
    return <div data-testid="media-item">{file.name}</div>;
  };
});

// Mock IntersectionObserver
const mockIntersectionObserver = jest.fn();
mockIntersectionObserver.mockReturnValue({
  observe: () => null,
  unobserve: () => null,
  disconnect: () => null
});
window.IntersectionObserver = mockIntersectionObserver;

describe('MediaGrid', () => {
  const createMockEntries = (count: number): Entry[] => {
    return Array.from({ length: count }, (_, i) => ({
      name: `test-${i}.jpg`,
      absPath: `/fake/path/test-${i}.jpg`,
      isDirectory: false,
      size: 1024,
      type: 'image/jpeg',
      modified: new Date().toISOString()
    }));
  };

  beforeEach(() => {
    jest.clearAllMocks();
  });

  it('renders nothing when no files are provided', () => {
    const { container } = render(<MediaGrid files={[]} onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    expect(container).toBeEmptyDOMElement();
  });

  it('renders up to 25 files initially', () => {
    const files = createMockEntries(30);
    render(<MediaGrid files={files} onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    
    const items = screen.getAllByTestId('media-item');
    expect(items).toHaveLength(25);
  });

  it('shows Load More button when more files are available', () => {
    const files = createMockEntries(30);
    render(<MediaGrid files={files} onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    
    expect(screen.getByTestId('load-more-button')).toBeInTheDocument();
  });

  it('loads more files when Load More button is clicked', () => {
    const files = createMockEntries(30);
    render(<MediaGrid files={files} onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    
    // Initially shows 25 items
    expect(screen.getAllByTestId('media-item')).toHaveLength(25);
    
    // Click Load More button
    fireEvent.click(screen.getByTestId('load-more-button'));
    
    // Should now show all 30 items
    expect(screen.getAllByTestId('media-item')).toHaveLength(30);
    
    // Load More button should be gone
    expect(screen.queryByTestId('load-more-button')).not.toBeInTheDocument();
  });

  it('does not show Load More button when all files are loaded', () => {
    const files = createMockEntries(20);
    render(<MediaGrid files={files} onPlayMedia={() => {}} currentlyPlayingMedia={null} />);
    
    expect(screen.queryByTestId('load-more-button')).not.toBeInTheDocument();
  });
});
