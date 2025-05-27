import React from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import '@testing-library/jest-dom';
import App from '../App'; // Adjust path if App.tsx is elsewhere

// Mock the fetch API
global.fetch = jest.fn();

// Mock MediaGrid and MediaItem to simplify App tests and focus on App logic
jest.mock('./MediaGrid', () => ({ filePaths }: { filePaths: string[] }) => (
  <div data-testid="media-grid">
    {filePaths.map(path => <div key={path} data-testid="media-item">{path}</div>)}
  </div>
));

// Mock console.error to avoid cluttering test output from expected error handling
// We can still assert if it was called if needed.
// jest.spyOn(console, 'error').mockImplementation(jest.fn());


describe('App Component', () => {
  const mockFetch = global.fetch as jest.Mock;

  beforeEach(() => {
    mockFetch.mockClear();
    // jest.clearAllMocks(); // Clears all mocks, including console.error if spied upon
    // console.error.mockClear(); // if using spyOn
  });

  test('renders initial state correctly', () => {
    render(<App />);
    expect(screen.getByPlaceholderText(/enter absolute directory path/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /load media/i })).toBeInTheDocument();
    // Initial welcome message (adjust text based on your App.tsx's initial message)
    expect(screen.getByText(/welcome! please enter an absolute directory path/i)).toBeInTheDocument();
  });

  test('user can type into directory input', () => {
    render(<App />);
    const input = screen.getByPlaceholderText(/enter absolute directory path/i) as HTMLInputElement;
    fireEvent.change(input, { target: { value: '/test/directory' } });
    expect(input.value).toBe('/test/directory');
  });

  describe('Clicking "Load Media" button', () => {
    test('with empty path: shows an error', async () => {
      render(<App />);
      const loadButton = screen.getByRole('button', { name: /load media/i });
      fireEvent.click(loadButton);
      // Wait for error message (adjust text based on your App.tsx's error message for empty path)
      expect(await screen.findByText(/please enter a directory path before clicking 'Load Media'/i)).toBeInTheDocument();
      expect(mockFetch).not.toHaveBeenCalled();
    });

    test('with valid path (mock successful fetch): displays loading, then MediaGrid with items', async () => {
      const mockMediaFiles = ['/path/to/image1.jpg', '/path/to/video1.mp4'];
      mockFetch.mockResolvedValueOnce({
        ok: true,
        json: async () => mockMediaFiles,
      });

      render(<App />);
      const input = screen.getByPlaceholderText(/enter absolute directory path/i);
      fireEvent.change(input, { target: { value: '/valid/path' } });
      const loadButton = screen.getByRole('button', { name: /load media/i });
      
      fireEvent.click(loadButton);

      // Check for loading state (adjust text based on your loading message)
      expect(screen.getByText(/loading media, please wait.../i)).toBeInTheDocument();
      
      // Wait for MediaGrid and items to appear
      await waitFor(() => {
        expect(screen.getByTestId('media-grid')).toBeInTheDocument();
        expect(screen.getAllByTestId('media-item')).toHaveLength(mockMediaFiles.length);
        expect(screen.getByText(mockMediaFiles[0])).toBeInTheDocument(); // Check if paths are rendered by mock
      });
      // Check for success message
      expect(screen.getByText(/Successfully loaded 2 media file\(s\)/i)).toBeInTheDocument();
    });

    test('with valid path (mock fetch returning no files): displays "no media found" message', async () => {
      mockFetch.mockResolvedValueOnce({
        ok: true,
        json: async () => [],
      });

      render(<App />);
      const input = screen.getByPlaceholderText(/enter absolute directory path/i);
      fireEvent.change(input, { target: { value: '/empty/path' } });
      fireEvent.click(screen.getByRole('button', { name: /load media/i }));

      await waitFor(() => {
        // Adjust text based on your App.tsx's "no media found" message
        expect(screen.getByText(/no media files \(images or videos\) found in the specified directory./i)).toBeInTheDocument();
      });
      expect(screen.queryByTestId('media-grid')).not.toBeInTheDocument();
    });

    test('with invalid path (mock fetch returning 404): displays error message', async () => {
      const errorMessage = 'Directory not found: "/invalid/path". Please ensure the path is correct and the server has access permissions.';
      mockFetch.mockResolvedValueOnce({
        ok: false,
        status: 404,
        json: async () => ({ error: 'The specified directory does not exist or is not accessible by the server.' }), 
      });
    
      render(<App />);
      const input = screen.getByPlaceholderText(/enter absolute directory path/i);
      fireEvent.change(input, { target: { value: '/invalid/path' } });
      fireEvent.click(screen.getByRole('button', { name: /load media/i }));
    
      await waitFor(() => {
        // Check for the specific error message thrown and set in App.tsx
        expect(screen.getByText(errorMessage)).toBeInTheDocument();
      });
      expect(screen.queryByTestId('media-grid')).not.toBeInTheDocument();
    });
  });

  describe('"Load More" button functionality', () => {
    const manyMediaFiles = Array.from({ length: 15 }, (_, i) => `/path/image${i + 1}.jpg`); // ITEMS_PER_PAGE is 10

    test('appears when there are more items to load, loads more, and disappears/disables', async () => {
      mockFetch.mockResolvedValueOnce({
        ok: true,
        json: async () => manyMediaFiles,
      });

      render(<App />);
      const input = screen.getByPlaceholderText(/enter absolute directory path/i);
      fireEvent.change(input, { target: { value: '/many/files' } });
      fireEvent.click(screen.getByRole('button', { name: /load media/i }));

      // Wait for initial items (10)
      await waitFor(() => expect(screen.getAllByTestId('media-item')).toHaveLength(10));
      
      // "Load More" button should be visible
      const loadMoreButton = screen.getByRole('button', { name: /load more \(5 remaining\)/i });
      expect(loadMoreButton).toBeInTheDocument();

      // Click "Load More"
      fireEvent.click(loadMoreButton);

      // Wait for all items to be loaded (15)
      await waitFor(() => expect(screen.getAllByTestId('media-item')).toHaveLength(15));

      // "Load More" button should no longer be present (or be disabled)
      expect(screen.queryByRole('button', { name: /load more/i })).not.toBeInTheDocument();
    });

     test('is not present if all items are loaded initially', async () => {
      const fewMediaFiles = Array.from({ length: 5 }, (_, i) => `/path/image${i + 1}.jpg`); // Less than ITEMS_PER_PAGE
      mockFetch.mockResolvedValueOnce({
        ok: true,
        json: async () => fewMediaFiles,
      });

      render(<App />);
      fireEvent.change(screen.getByPlaceholderText(/enter absolute directory path/i), { target: { value: '/few/files' } });
      fireEvent.click(screen.getByRole('button', { name: /load media/i }));

      await waitFor(() => expect(screen.getAllByTestId('media-item')).toHaveLength(5));
      expect(screen.queryByRole('button', { name: /load more/i })).not.toBeInTheDocument();
    });
  });
});
