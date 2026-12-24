import { sourceCatalog } from '@/lib/i18n/source-catalog'

export const statusCatalog: Record<string, { tr: string; en: string }> = {
  "Bilgisayar sertifikaları (mTLS)": { tr: "Bilgisayar sertifikaları (mTLS)", en: "Computer certificates (mTLS)" },
  "Veren sertifika": { tr: "Veren sertifika", en: "Issuer certificate" },
  "{0} gün sonra doluyor": { tr: "{0} gün sonra doluyor", en: "expires in {0} days" },
  "{0} {1} {2} dakikadan uzun süredir sessiz.": { tr: "{0} {1} {2} dakikadan uzun süredir sessiz.", en: "{0} {1} have been silent for more than {2} minutes." },
  "Sertifikalar": { tr: "Sertifikalar", en: "Certificates" },
  "Her şey yolunda": { tr: "Her şey yolunda", en: "Everything is fine" },
  "Genel HTTPS sertifikası": { tr: "Genel HTTPS sertifikası", en: "Public HTTPS certificate" },
  "Sistem durumu alınamadı": { tr: "Sistem durumu alınamadı", en: "System status could not be loaded" },
}

Object.assign(sourceCatalog, statusCatalog)
