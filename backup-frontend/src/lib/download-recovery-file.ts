export function downloadRecoveryFile(file: string) {
  const url = URL.createObjectURL(new Blob([file], { type: 'application/x-pem-file' }))
  try {
    const link = document.createElement('a')
    link.href = url
    link.download = 'backup-recovery-file.pem'
    link.click()
  } finally {
    URL.revokeObjectURL(url)
  }
}
