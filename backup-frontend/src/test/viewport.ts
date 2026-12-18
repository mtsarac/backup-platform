export function setViewport(large: boolean) {
  window.matchMedia = ((query: string) => ({
    matches: large, media: query, onchange: null,
    addEventListener: () => undefined, removeEventListener: () => undefined,
    addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
  })) as typeof window.matchMedia
}

export function setViewportWidth(width: number) {
  window.matchMedia = ((query: string) => {
    const minimum = /min-width:\s*(\d+)px/.exec(query)
    return {
      matches: !minimum || width >= Number(minimum[1]), media: query, onchange: null,
      addEventListener: () => undefined, removeEventListener: () => undefined,
      addListener: () => undefined, removeListener: () => undefined, dispatchEvent: () => false,
    }
  }) as typeof window.matchMedia
}
