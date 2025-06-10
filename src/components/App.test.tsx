import React from 'react';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import App from '../App';

describe('App Component', () => {
  test('renders initial state correctly', () => {
    render(<App />);
    expect(screen.getByRole('heading', { name: /file-based media gallery/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /home/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /up/i })).toBeInTheDocument();
    });

  // Add more tests here as you update the UI
});
