module.exports = {
  // Default to 'node' for backend, override in project-specific configs or with --env flag if needed
  // testEnvironment: 'node', 
  
  projects: [
    {
      displayName: 'backend',
      testEnvironment: 'node',
      preset: 'ts-jest',
      roots: ['<rootDir>/server'],
      moduleNameMapper: {
        // Mappings for backend if any
      },
    },
    {
      displayName: 'frontend',
      testEnvironment: 'jsdom', // Use jsdom for React components
      preset: 'ts-jest',
      roots: ['<rootDir>/src'],
      setupFilesAfterEnv: ['<rootDir>/jest.setup.frontend.js'], // Setup for jest-dom matchers
      moduleNameMapper: {
        // Mock CSS Modules (if you use them) or other static assets
        '\\.(css|less|scss|sass)$': 'identity-obj-proxy', // Handles CSS imports
        // '\\.(jpg|jpeg|png|gif|webp|svg)$': '<rootDir>/__mocks__/fileMock.js', // For image mocks
      },
      transform: {
        '^.+\\.tsx?$': ['ts-jest', { 
          tsconfig: 'tsconfig.json', // Ensure frontend tsconfig is used
          // diagnostics: { warnOnly: true } // Optional: if you have TS issues not critical for tests
        }],
      },
    }
  ],
  // Coverage options (optional)
  // collectCoverage: true,
  // coverageDirectory: 'coverage',
  // collectCoverageFrom: [
  //   'src/**/*.{ts,tsx}',
  //   'server/**/*.ts',
  //   '!src/**/*.d.ts', // Exclude type definition files
  //   '!server/**/*.d.ts',
  // ],
};
