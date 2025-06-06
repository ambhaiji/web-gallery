import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import App from '../App';

// Mock the File System Access API
const mockFile = new File([''], 'test.jpg', { type: 'image/jpeg' });
const mockVideoFile = new File([''], 'test.mp4', { type: 'video/mp4' });

// Mock MediaGrid and MediaItem to simplify App tests
jest.mock('./MediaGrid', () => ({ files }: { files: File[] }) => (
  <div data-testid="media-grid">
    {files.map((file, index) => (
      <div key={`${file.name}-${index}`} data-testid="media-item">
        {file.name}
      </div>
    ))}
  </div>
));

describe('App Component', () => {
  beforeEach(() => {
    // Reset mocks before each test
    jest.clearAllMocks();
  });

  test('renders initial state correctly', () => {
    render(<App />);
    expect(screen.getByText(/local media gallery/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /select directory/i })).toBeInTheDocument();
  });

  test('shows error when File System Access API is not supported', async () => {
    // Mock that showDirectoryPicker is not available
    delete (window as any).showDirectoryPicker;
    
    render(<App />);
    const selectButton = screen.getByRole('button', { name: /select directory/i });
    fireEvent.click(selectButton);

    expect(await screen.findByText(/your browser does not support the file system access api/i)).toBeInTheDocument();
  });

  test('handles directory selection and displays media files', async () => {
    // Mock showDirectoryPicker and file system access
    const mockDirectoryHandle = {
      kind: 'directory',
      name: 'test-dir',
      values: async function* () {
        yield {
          kind: 'file',
          name: 'test.jpg',
          getFile: async () => mockFile
        };
        yield {
          kind: 'file',
          name: 'test.mp4',
          getFile: async () => mockVideoFile
        };
      }
    };

    (window as any).showDirectoryPicker = jest.fn().mockResolvedValue(mockDirectoryHandle);

    render(<App />);
    const selectButton = screen.getByRole('button', { name: /select directory/i });
    fireEvent.click(selectButton);

    // Check loading state
    expect(screen.getByText(/loading/i)).toBeInTheDocument();

    // Wait for files to be loaded
    await waitFor(() => {
      expect(screen.getByText(/successfully loaded 2 media file\(s\)/i)).toBeInTheDocument();
    });

    // Check that media grid is rendered with the files
    expect(screen.getByTestId('media-grid')).toBeInTheDocument();
    expect(screen.getAllByTestId('media-item')).toHaveLength(2);
  });

  test('handles empty directory selection', async () => {
    // Mock showDirectoryPicker with empty directory
    const mockEmptyDirectoryHandle = {
      kind: 'directory',
      name: 'empty-dir',
      values: async function* () {
        // No files
      }
    };

    (window as any).showDirectoryPicker = jest.fn().mockResolvedValue(mockEmptyDirectoryHandle);

    render(<App />);
    const selectButton = screen.getByRole('button', { name: /select directory/i });
    fireEvent.click(selectButton);

    await waitFor(() => {
      expect(screen.getByText(/no media files \(images or videos\) found in the selected directory/i)).toBeInTheDocument();
    });
  });

  test('handles directory selection cancellation', async () => {
    // Mock showDirectoryPicker to simulate user cancellation
    (window as any).showDirectoryPicker = jest.fn().mockRejectedValue({ name: 'AbortError' });

    render(<App />);
    const selectButton = screen.getByRole('button', { name: /select directory/i });
    fireEvent.click(selectButton);

    await waitFor(() => {
      expect(screen.getByText(/directory selection was cancelled/i)).toBeInTheDocument();
    });
  });
});
