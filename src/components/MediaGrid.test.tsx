import React from 'react';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import MediaGrid from './MediaGrid'; // Adjust path as necessary

// Mock MediaItem to isolate MediaGrid tests
// and to prevent actual media loading attempts or complex rendering.
jest.mock('./MediaItem', () => ({ filePath }: { filePath: string }) => (
  <div data-testid="media-item" data-filepath={filePath}>
    {filePath.split(/[\\/]/).pop()} {/* Display filename for easier assertion */}
  </div>
));

describe('MediaGrid Component', () => {
  test('renders correctly with a list of file paths', () => {
    const filePaths = ['/path/image1.jpg', '/path/video1.mp4', '/path/image2.png'];
    render(<MediaGrid filePaths={filePaths} />);

    // Check if the grid container is rendered (using the class name from MediaGrid.css)
    const gridContainer = screen.getByRole('generic', { name: '' }); // The div has no explicit role or name
    expect(gridContainer).toHaveClass('media-grid');


    // Check if MediaItem is rendered for each path
    const mediaItems = screen.getAllByTestId('media-item');
    expect(mediaItems).toHaveLength(filePaths.length);

    // Check if file paths are passed correctly (via data-filepath or displayed text)
    mediaItems.forEach((item, index) => {
      expect(item).toHaveAttribute('data-filepath', filePaths[index]);
      expect(item).toHaveTextContent(filePaths[index].split(/[\\/]/).pop() as string);
    });
  });

  test('renders null when no file paths are provided (or empty array)', () => {
    const { container } = render(<MediaGrid filePaths={[]} />);
    // MediaGrid is designed to return null if filePaths is empty.
    // So, the container itself should be empty, or not contain 'media-grid'.
    expect(container.querySelector('.media-grid')).not.toBeInTheDocument();
    // Or check if the container itself is empty if MediaGrid truly returns null
    expect(container).toBeEmptyDOMElement();

  });
   test('renders null when filePaths prop is undefined', () => {
    const { container } = render(<MediaGrid filePaths={undefined as any} />);
     // Similar to empty array, should render nothing or an empty container.
    expect(container.querySelector('.media-grid')).not.toBeInTheDocument();
    expect(container).toBeEmptyDOMElement();
  });

  test('renders correctly with a single file path', () => {
    const filePaths = ['/path/image1.jpg'];
    render(<MediaGrid filePaths={filePaths} />);
    
    const mediaItems = screen.getAllByTestId('media-item');
    expect(mediaItems).toHaveLength(1);
    expect(mediaItems[0]).toHaveAttribute('data-filepath', filePaths[0]);
  });
});
