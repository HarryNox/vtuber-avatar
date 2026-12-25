import js from '@eslint/js';
import tseslint from 'typescript-eslint';

export default tseslint.config(
  { ignores: ['dist', 'public', 'node_modules', '.wrangler', 'verify-out'] },
  js.configs.recommended,
  ...tseslint.configs.strict,
  {
    files: ['**/*.ts'],
    rules: { '@typescript-eslint/no-non-null-assertion': 'off' },
  },
  {
    files: ['**/*.mjs', '**/*.js'],
    languageOptions: {
      globals: { console: 'readonly', process: 'readonly', fetch: 'readonly', Buffer: 'readonly', setTimeout: 'readonly', URL: 'readonly',
        window: 'readonly', document: 'readonly', performance: 'readonly', Image: 'readonly',
        atob: 'readonly', setInterval: 'readonly', navigator: 'readonly', DOMException: 'readonly', createImageBitmap: 'readonly', Blob: 'readonly', OffscreenCanvas: 'readonly', innerWidth: 'readonly' },
    },
  },
);
