import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import Breadcrumbs from './Breadcrumbs';

describe('Breadcrumbs', () => {
  it('renders Home and path segments', () => {
    render(<Breadcrumbs path={'C:\\Users\\Test\\Pictures'} onNavigate={() => {}} />);
    expect(screen.getByRole('button', { name: /home/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /C:/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Users/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Test/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Pictures/i })).toBeInTheDocument();
  });

  it('calls onNavigate with correct path when a segment is clicked', () => {
    const mockNavigate = jest.fn();
    render(<Breadcrumbs path={'C:\\Users\\Test'} onNavigate={mockNavigate} />);
    fireEvent.click(screen.getByRole('button', { name: /Users/i }));
    expect(mockNavigate).toHaveBeenCalledWith('C:\\Users');
  });

  it('calls onNavigate with root when Home is clicked', () => {
    const mockNavigate = jest.fn();
    render(<Breadcrumbs path={'C:\\Users'} onNavigate={mockNavigate} />);
    fireEvent.click(screen.getByRole('button', { name: /home/i }));
    expect(mockNavigate).toHaveBeenCalledWith('/');
  });
}); 