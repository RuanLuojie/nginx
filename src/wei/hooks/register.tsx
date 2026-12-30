import { atom, read, update } from 'claude-code'
import type { EngineInterface, Register } from 'claude-code'

import type { Found, Row, View } from '../types'

const PANE = 'plan-pane'
const FIRST = 3
const GIVEN = 5
const MOST = 50
const EVERYONE = '共用'
const view = atom({ plugin: 'wei', key: 'view' } as const, { rows: null, project: '', feature: '', error: '', asked: '', scope: '', found: null, isAll: false }, { shape: 'view-9' })

/** 問 wei 的服務一件事：答案多長都收得完 */
const ask = async <T,>($: EngineInterface, request: { ask: 'rows' | 'find' | 'wait'; project?: string; sentence?: string; limit?: number; version?: string }): Promise<T> => {
  const env = { ...(await $.process.hookEnv()), WEI_PANE: await $.session.id() }
  let answer = ''
  for await (const { stream, text } of $.process.spawn({ argv: [`${$.plugin.root}/bin/wei`, 'ask'], env, input: JSON.stringify(request) })) {
    if (stream === 'stdout') answer += text
  }
  const { done, failed } = JSON.parse(answer) as { done: T; failed: string }
  if (failed !== '') throw new Error(failed)
  return done
}

/** 重新整理：讀全部專案的 PLAN */
const refresh = async ($: EngineInterface): Promise<void> => {
  const rows = (await ask<Row[]>($, { ask: 'rows' })).filter(one => one.type === 'plan')
  await update($, view, (old): View => ({ ...old, error: '', rows }))
}

/** 跟著 PLAN 變：有人改了就重讀，面板上一直是現在這一版；服務關著就停在這裡，按重新整理再接著跟 */
const follow = async ($: EngineInterface): Promise<void> => {
  let version = ''
  try {
    for (;;) {
      version = await ask<string>($, { ask: 'wait', version })
      await refresh($)
    }
  } catch {
    await update($, view, (old): View => ({ ...old, error: '讀不到 PLAN：wei 的服務沒有開，開一段新的對話就會啟動' }))
  }
}

/** 查詢：在專案裡就只查那個專案；scope 是專案名稱，空的是全部專案 */
const search = async ($: EngineInterface, text: string, scope: string): Promise<void> => {
  const asked = text.trim()
  await update($, view, (old): View => ({ ...old, error: '', asked, scope, found: null, feature: '', isAll: false }))
  if (asked === '') return
  try {
    const found = await ask<Found[]>($, { ask: 'find', sentence: asked, project: scope, limit: MOST })
    await update($, view, (old): View => (old.asked === asked && old.scope === scope ? { ...old, found } : old))
  } catch {
    await update($, view, (old): View => ({ ...old, asked: '', error: '查不了：wei 的服務沒有開，開一段新的對話就會啟動' }))
  }
}

let following: Promise<void> | null = null

/** 重讀一次；沒在跟著變的就接著跟 */
const again = async ($: EngineInterface): Promise<void> => {
  if (following === null) {
    following = follow($).catch(() => undefined).finally(() => {
      following = null
    })
    return
  }
  await refresh($).catch(() => undefined)
}

/** 面板：註冊指令、打開面板、畫出專案、功能、全文和查詢結果 */
export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    await $.command.register({ name: 'plan-pane', description: '在對話旁邊看每個專案的 PLAN，也能查' })
    const started = await next(e)
    void again($)
    void $.ui.open({ id: PANE, title: 'PLAN' })
    return started
  })

  on('command.run', { command: 'plan-pane' }, async $ => {
    await $.ui.open({ id: PANE, title: 'PLAN' })
    await again($)
    return { text: '' }
  })

  on('ui.render', { component: 'Pane', requestId: PANE }, async ($, e) => {
    const { Box, Button, Input, Markdown, Text } = $.ui.resolve(e)
    const { rows: known, project, feature, error, asked, scope, found, isAll } = await read($, view)
    const rows = known ?? []
    const projects = [...new Set(rows.map(one => one.project))]
      .sort((a, b) => Number(b === EVERYONE) - Number(a === EVERYONE) || a.localeCompare(b))
      .map(name => {
        const own = rows.filter(one => one.project === name)
        const features = [...new Set(own.map(one => one.feature))].map(each => {
          const items = own.filter(one => one.feature === each)
          return { name: each, items, isOpen: items.some(one => !one.settled) }
        })
        return { name, features: [...features.filter(one => one.isOpen), ...features.filter(one => !one.isOpen)] }
      })
    const features = projects.find(one => one.name === project)?.features ?? []
    const at = features.findIndex(one => one.name === feature)
    const shown = features[at]
    const isAsking = asked !== '' && !shown
    /** 換頁：到某一層，查詢結果丟掉 */
    const go = (to: string, into: string) => () => update($, view, (old): View => ({ ...old, project: to, feature: into, asked: '' }))
    /** 看全文：查詢結果留著，回得去 */
    const see = (to: string, into: string) => () => update($, view, (old): View => ({ ...old, project: to, feature: into }))

    return (
      <Box flexDirection="column" gap="sm">
        <Box gap="sm" flexWrap="wrap" alignItems="center">
          <Button key="projects" label="全部專案" onPress={go('', '')} />
          {project !== '' && <Button key="features" label={`${project} 全部功能`} onPress={go(project, '')} />}
          {shown && asked !== '' && <Button key="found" label="回查詢結果" onPress={see(scope, '')} />}
          {shown && asked === '' && <Button key="before" label="上一個" onPress={go(project, features.at(at - 1)?.name ?? '')} />}
          {shown && asked === '' && <Button key="after" label="下一個" onPress={go(project, features[(at + 1) % features.length]?.name ?? '')} />}
          <Button key="again" label="重新整理" onPress={() => again($)} />
          {!shown && <Input key="ask" placeholder="查 PLAN" value={asked} submitLabel="查" onSubmit={text => void search($, text, project)} />}
        </Box>
        {error !== '' && <Text color="error">{error}</Text>}
        {known === null && error === '' && <Text dimColor>正在讀 PLAN</Text>}
        {known?.length === 0 && <Text dimColor>還沒有 PLAN：跟 Claude 講你要做成什麼，他會存在這裡</Text>}
        {isAsking && !found && <Text dimColor>正在查</Text>}
        {isAsking && found && (
          <Box flexDirection="column" gap="sm">
            <Box justifyContent="space-between"><Text mono dimColor>PLAN</Text><Text mono dimColor>分數</Text></Box>
            {found.length === 0 && <Text mono dimColor>└ 這裡還沒有 PLAN</Text>}
            {found.slice(0, isAll ? undefined : GIVEN).map(({ row: one, score }) => (
              <Box key={`row/${one.id}`} flexDirection="column">
                <Box justifyContent="space-between">
                  <Button key={`see/${one.id}`} plain onPress={see(one.project, one.feature)}><Text mono bold>{one.feature}：{one.item}</Text></Button>
                  <Text mono dimColor>{score.toFixed(2)}</Text>
                </Box>
                <Text>{one.content}</Text>
                <Text mono dimColor>{one.project}  #{one.id}  {one.updated_at.slice(0, 10)}</Text>
              </Box>
            ))}
            {!isAll && found.length > GIVEN && <Button key="all" label="看更多" onPress={() => update($, view, (old): View => ({ ...old, isAll: true }))} />}
          </Box>
        )}
        {!shown && !isAsking && projects.length > 0 && (
          <Box justifyContent="space-between">
            <Text mono dimColor>{project === '' ? '專案' : '功能'}</Text>
            <Box>
              {project === '' && <Box width={8} justifyContent="flex-end"><Text mono dimColor>功能</Text></Box>}
              <Box width={8} justifyContent="flex-end"><Text mono dimColor>{project === '' ? '未定' : '狀態'}</Text></Box>
            </Box>
          </Box>
        )}
        {project === '' && !isAsking && projects.map(one => {
          const open = one.features.filter(each => each.isOpen).length
          const more = one.features.length - FIRST
          return (
            <Box key={one.name} flexDirection="column">
              <Box justifyContent="space-between" alignItems="center">
                <Button key={`project/${one.name}`} plain onPress={go(one.name, '')}><Text mono bold>{one.name}</Text></Button>
                <Box>
                  <Box width={8} justifyContent="flex-end"><Text mono>{one.features.length}</Text></Box>
                  <Box width={8} justifyContent="flex-end">{open > 0 ? <Text mono color="warning">{open}</Text> : <Text mono dimColor>0</Text>}</Box>
                </Box>
              </Box>
              {one.features.slice(0, FIRST).map((each, at, first) => (
                <Box key={each.name} justifyContent="space-between" alignItems="center">
                  <Button key={`${one.name}/${each.name}`} plain onPress={go(one.name, each.name)}><Text mono dimColor>{more <= 0 && at === first.length - 1 ? '└ ' : '├ '}</Text><Text mono>{each.name}</Text></Button>
                  {each.isOpen && <Text mono color="warning">未定</Text>}
                </Box>
              ))}
              {more > 0 && <Button key={`more/${one.name}`} plain onPress={go(one.name, '')}><Text mono dimColor>└ 還有 {more} 個</Text></Button>}
            </Box>
          )
        })}
        {project !== '' && !shown && !isAsking && (
          <Box flexDirection="column">
            {features.map((one, at) => (
              <Box key={one.name} justifyContent="space-between" alignItems="center">
                <Button key={`${project}/${one.name}`} plain onPress={go(project, one.name)}><Text mono dimColor>{at === features.length - 1 ? '└ ' : '├ '}</Text><Text mono>{one.name}</Text></Button>
                {one.isOpen ? <Text mono color="warning">未定</Text> : <Text mono dimColor>已定</Text>}
              </Box>
            ))}
          </Box>
        )}
        {shown && (
          <Markdown text={`## ${shown.name}\n\n${shown.items[0]?.purpose ?? ''}\n\n${shown.isOpen ? '未定' : '已定'}\n\n${shown.items.filter(one => one.item !== '目的').map(one => `- **${one.item}**：${one.content}`).join('\n')}`} />
        )}
      </Box>
    )
  })
}
