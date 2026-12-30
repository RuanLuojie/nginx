export type Row = {
  id: number
  type: 'plan' | 'project'
  project: string
  feature: string
  item: string
  content: string
  purpose: string
  settled: boolean
  updated_at: string
}
export type Found = { row: Row; score: number }
export type View = { rows: Row[] | null; project: string; feature: string; error: string; asked: string; scope: string; found: Found[] | null; isAll: boolean }

declare module 'claude-code' {
  interface PluginState {
    wei: { view: Shaped<View> }
  }
}
