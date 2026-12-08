export type Complete<T> = { [K in keyof T]-?: NonNullable<T[K]> }
