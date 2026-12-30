import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { describe, expect, it } from 'vitest'
import { createI18n } from 'vue-i18n'

import de from '@/i18n/locales/de'
import en from '@/i18n/locales/en'
import sk from '@/i18n/locales/sk'
import type { PlayerNotificationItem } from '@/types'
import { resolveNotificationCopy } from '../notificationText'

const API_ROOT = join(__dirname, '../../../../Api')
const LOCALES = { en, sk, de }

function csharpFiles(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    if (entry.isDirectory()) {
      return ['bin', 'obj', 'Migrations'].includes(entry.name) ? [] : csharpFiles(join(dir, entry.name))
    }
    return entry.name.endsWith('.cs') ? [join(dir, entry.name)] : []
  })
}

/** The top-level parts of a C# argument or initializer list, skipping over strings and brackets. */
function splitTopLevel(source: string, open: number): string[] {
  const parts: string[] = []
  let depth = 0
  let start = open + 1
  for (let i = open; i < source.length; i++) {
    const char = source[i]
    if (char === '"') {
      // Interpolation holes may hold strings of their own.
      let holes = 0
      const interpolated = source[i - 1] === '$'
      for (i++; source[i] !== '"' || holes > 0; i++) {
        if (source[i] === '\\') i++
        else if (interpolated && source[i] === '{') holes++
        else if (interpolated && source[i] === '}') holes--
        else if (source[i] === '"') i = source.indexOf('"', i + 1)
        if (i < 0 || i >= source.length) throw new Error(`Unreadable string at ${open}`)
      }
    } else if ('([{'.includes(char!)) {
      depth++
    } else if (')]}'.includes(char!)) {
      if (--depth === 0) {
        parts.push(source.slice(start, i))
        return parts.map((part) => part.trim()).filter(Boolean)
      }
    } else if (char === ',' && depth === 1) {
      parts.push(source.slice(start, i))
      start = i + 1
    }
  }
  throw new Error('Unbalanced brackets')
}

/** Every `new NotificationText(...)` of the game API with its possible keys and argument names. */
function serverTexts() {
  return csharpFiles(API_ROOT).flatMap((file) => {
    const source = readFileSync(file, 'utf8')
    return [...source.matchAll(/new NotificationText\(/g)].map((match) => {
      const [keyArg, , , argsArg] = splitTopLevel(source, match.index + match[0].length - 1)
      let initializer = argsArg
      // Arguments shared by two texts are declared in a variable of their own.
      if (initializer && !initializer.startsWith('new')) {
        const declaration = source.indexOf(`var ${initializer} = new`)
        initializer = source.slice(source.indexOf('new', declaration))
      }
      const names = initializer ? splitTopLevel(initializer, initializer.indexOf('{')).map((part) => part.split('=')[0]!.trim()) : []
      return { file, keys: [...keyArg!.matchAll(/"(\w+)"/g)].map((key) => key[1]!), names }
    })
  })
}

const placeholders = (text: string) => [...new Set(text.match(/\{\w+\}/g) ?? [])].sort()

describe('server notification texts', () => {
  const texts = serverTexts()

  it('finds the texts the game API sends', () => {
    expect(texts.length).toBeGreaterThan(60)
    expect(texts.every((text) => text.keys.length > 0)).toBe(true)
  })

  it('creates notifications only through the service, which requires a text', () => {
    const elsewhere = csharpFiles(API_ROOT).filter(
      (file) => !file.endsWith('PlayerNotificationService.cs') && /new PlayerNotification\b(?![A-Za-z])|PlayerNotifications\.Add\(/.test(readFileSync(file, 'utf8')),
    )
    expect(elsewhere).toEqual([])
  })

  it.each(Object.entries(LOCALES))('%s has every key, filled by the arguments sent', (_, locale) => {
    const catalog = locale.serverNotifications as unknown as Record<string, { title: string; body: string }>
    const problems = texts.flatMap(({ keys, names }) =>
      keys.flatMap((key) => {
        const entry = catalog[key]
        if (!entry) return [`${key}: missing`]
        return placeholders(`${entry.title} ${entry.body}`)
          .filter((placeholder) => !names.includes(placeholder.slice(1, -1)))
          .map((placeholder) => `${key}: no argument for ${placeholder}`)
      }),
    )
    expect(problems).toEqual([])
  })

  it('has the same keys and placeholders in every language', () => {
    for (const locale of [sk, de]) {
      for (const [key, value] of Object.entries(en.serverNotifications)) {
        const other = (locale.serverNotifications as unknown as Record<string, object>)[key]
        expect(other, key).toBeDefined()
        for (const [field, text] of Object.entries(value)) {
          const translated = (other as Record<string, string>)[field]
          expect(translated, `${key}.${field}`).toBeTruthy()
          expect(placeholders(translated!), `${key}.${field}`).toEqual(placeholders(text))
        }
      }
    }
  })

  it('formats numbers and translates catalog items and nested texts for the player', () => {
    const i18n = createI18n({ legacy: false, locale: 'de', messages: LOCALES })
    const { t, te } = i18n.global
    const item = (bodyKey: string, params: object) =>
      resolveNotificationCopy(
        { title: 'x', message: 'x', titleKey: null, bodyKey, bodyParamsJson: JSON.stringify(params) } as PlayerNotificationItem,
        t as (key: string, params?: Record<string, unknown>) => string,
        te,
        'de',
      ).message

    expect(item('serverNotifications.depositReturned.body', { bank: 'A', amount: { money: 40000.5 }, currency: 'EUR', account: '9' })).toBe(
      'A wurde geschlossen. Ihre Einlage von 40.000,50 EUR liegt auf Konto 9.',
    )
    expect(item('serverNotifications.commodityShockUp.body', { resource: { resource: 'wood', name: 'Wood' } })).toBe('Die Preise für Holz steigen wegen Lieferengpässen stark an.')
    expect(
      item('serverNotifications.achievementUnlocked.body', {
        badge: { key: 'badge.FIRST_MILLION' },
        condition: { key: 'badgeCondition.FIRST_MILLION' },
      }),
    ).toContain('„Erste Million“')
  })
})
