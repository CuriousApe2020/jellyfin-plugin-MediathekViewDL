// Manual downloads carry no subscription: the queue reports null, the history stores Guid.Empty.
const EMPTY_GUID = '00000000-0000-0000-0000-000000000000'

/**
 * Builds a lookup from subscription id to subscription name.
 * @param {Array} subscriptions - Subscriptions as returned by the API.
 * @returns {Map<string, string>} - Lower-cased id to name.
 */
export function buildSubscriptionNameMap(subscriptions) {
  const map = new Map()
  for (const sub of subscriptions || []) {
    if (sub?.Id) {
      map.set(String(sub.Id).toLowerCase(), sub.Name || 'Unbenanntes Abo')
    }
  }
  return map
}

/**
 * Describes where a download came from: a subscription by name, a manual download, or a
 * subscription that has since been deleted.
 * @param {string|null|undefined} subscriptionId - The SubscriptionId of a download or history entry.
 * @param {Map<string, string>} subscriptionNames - From buildSubscriptionNameMap.
 * @returns {{ label: string, kind: 'subscription'|'manual'|'deleted' }}
 */
export function getDownloadSource(subscriptionId, subscriptionNames) {
  const id = subscriptionId ? String(subscriptionId).toLowerCase() : ''
  if (!id || id === EMPTY_GUID) {
    return { label: 'Manuell', kind: 'manual' }
  }

  const name = subscriptionNames?.get(id)
  if (name) {
    return { label: `Abo: ${name}`, kind: 'subscription' }
  }

  return { label: 'Gelöschtes Abo', kind: 'deleted' }
}
