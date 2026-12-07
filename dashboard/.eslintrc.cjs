module.exports = {
  root: true,
  env: { browser: true, es2021: true, node: true },
  extends: [
    'eslint:recommended',
    'plugin:react/recommended',
    'plugin:react/jsx-runtime',
    'plugin:react-hooks/recommended',
  ],
  parserOptions: { ecmaVersion: 'latest', sourceType: 'module', ecmaFeatures: { jsx: true } },
  settings: { react: { version: 'detect' } },
  plugins: ['react-refresh'],
  ignorePatterns: ['dist', 'node_modules', 'coverage', 'playwright-report'],
  rules: {
    // Dev-only HMR hint; several modules intentionally export helpers/hooks alongside a component
    // (chart range constants, table utilities, context hooks). Not a correctness rule.
    'react-refresh/only-export-components': 'off',
    'no-unused-vars': ['error', { argsIgnorePattern: '^_', varsIgnorePattern: '^_' }],
    // PropTypes are used on shared primitives but not enforced on route views.
    'react/prop-types': 'off',
  },
  overrides: [
    {
      // Hard-coded user-visible strings (I18N.md). Every word a user reads comes from the i18n catalogs.
      // JSX text may hold punctuation only; anything with letters goes through t(). Protocol constants such
      // as header names may be written as an expression, {'Accept-Encoding'}, which makes the exception
      // visible in review. Text-bearing props may hold technical example values (URLs, header names, paths),
      // but not words or phrases.
      files: ['src/**/*.jsx'],
      excludedFiles: ['src/**/*.test.jsx', 'src/test/**'],
      rules: {
        'no-restricted-syntax': [
          'error',
          {
            selector: 'JSXText[value=/[A-Za-z]/]',
            message: 'Hard-coded UI text. Add a key to src/i18n/locales/en/translation.json (and every locale) and use t().',
          },
          {
            selector:
              'JSXAttribute[name.name=/^(aria-label|aria-description|aria-placeholder|aria-roledescription|aria-valuetext|title|placeholder|alt|label|tip|tooltip)$/] > Literal[value=/^[A-Za-z]*[a-z][A-Za-z]*( +[A-Za-z0-9]+)* *(\\.\\.\\.|…)?$/]',
            message: 'Hard-coded UI text in a prop. Use t() so the text is translated.',
          },
        ],
      },
    },
  ],
};
