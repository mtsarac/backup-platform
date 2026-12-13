export function rootAbsolutePath(reference: string, isWindows: boolean): string | null {
  if (isWindows) return /^[a-z]$/.test(reference) ? `${reference.toUpperCase()}:\\` : null
  return reference === 'computer' ? '/' : null
}

export function joinAbsolutePath(root: string, relativePath: string, isWindows: boolean): string {
  if (!relativePath) return root
  return isWindows
    ? `${root.replace(/\\+$/, '')}\\${relativePath.split('/').join('\\')}`
    : `${root.replace(/\/+$/, '')}/${relativePath}`
}
