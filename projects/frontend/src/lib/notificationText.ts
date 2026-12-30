import type { PlayerNotificationItem } from '@/types'
import { getLocalizedProductName, getLocalizedResourceName } from '@/lib/catalogPresentation'

type TranslateFn = (key: string, params?: Record<string, unknown>) => string
type HasKeyFn = (key: string) => boolean

interface Translation {
  translate: TranslateFn
  hasKey: HasKeyFn
  locale: string
}

/**
 * The server sends numbers as numbers, texts of their own as `{ key }` and catalog items as
 * `{ resource | product: slug, name }`, so that each is shown in the player's language.
 */
function localizeParam(value: unknown, { translate, hasKey, locale }: Translation): unknown {
  if (typeof value === 'number') {
    return new Intl.NumberFormat(locale, { maximumFractionDigits: 4 }).format(value)
  }

  if (!value || typeof value !== 'object') {
    return value
  }

  const { key, resource, product, name } = value as Record<string, string | undefined>
  if (key) {
    const fullKey = `serverNotifications.${key}`
    return hasKey(fullKey) ? translate(fullKey) : key
  }

  if (resource) {
    return getLocalizedResourceName({ slug: resource, name: name ?? resource }, locale)
  }

  return product ? getLocalizedProductName({ slug: product, name: name ?? product }, locale) : value
}

function parseNotificationParams(bodyParamsJson?: string | null): Record<string, unknown> | null {
  if (!bodyParamsJson?.trim()) {
    return {}
  }

  try {
    const parsed = JSON.parse(bodyParamsJson) as unknown
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>
    }
  } catch {
    return null
  }

  return null
}

function resolveNotificationField(fallbackValue: string, key: string | null | undefined, bodyParamsJson: string | null | undefined, translation: Translation): string {
  const fallback = fallbackValue.trim()
  if (!key || !translation.hasKey(key)) {
    return fallback
  }

  const params = parseNotificationParams(bodyParamsJson)
  if (params === null) {
    return fallback
  }

  const localized = Object.fromEntries(Object.entries(params).map(([name, value]) => [name, localizeParam(value, translation)]))
  return translation.translate(key, localized)
}

export function resolveNotificationCopy(item: PlayerNotificationItem, translate: TranslateFn, hasKey: HasKeyFn, locale = 'en'): { title: string; message: string } {
  const translation = { translate, hasKey, locale }
  return {
    title: resolveNotificationField(item.title, item.titleKey, item.bodyParamsJson, translation),
    message: resolveNotificationField(item.message, item.bodyKey, item.bodyParamsJson, translation),
  }
}
