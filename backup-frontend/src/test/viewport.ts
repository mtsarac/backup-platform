export function setViewport(large: boolean) {
  window.matchMedia = ((query: string) => ({
    matches: large, media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined,
    addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as typeof window.matchMedia
}
