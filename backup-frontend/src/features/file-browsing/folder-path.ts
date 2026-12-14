export function joinAbsolutePath(root: string, relativePath: string, isWindows: boolean): string {
  if (!relativePath) return root
  return isWindows
    ? `${root.replace(/\\+$/, '')}\\${relativePath.split('/').join('\\')}`
    : `${root.replace(/\/+$/, '')}/${relativePath}`
}
