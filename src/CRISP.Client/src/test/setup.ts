import '@testing-library/jest-dom/vitest'

// jsdom has no layout, so it lacks the observer that Radix's switch and checkbox measure with.
globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
}
