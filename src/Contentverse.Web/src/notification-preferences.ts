import type { UserNotification, UserPreferenceSet } from './types'

export const notificationToastPreferenceKey = 'preferences.notifications.toast-mode'
export const notificationDesktopAlertPreferenceKey = 'preferences.notifications.desktop-alerts'

export type NotificationToastMode = 'All' | 'ActionRequired' | 'Off'
export type NotificationDesktopAlertMode = 'Enabled' | 'Off'

export function notificationToastMode(preferences?: UserPreferenceSet): NotificationToastMode {
  const value = preferences?.values.find(item => item.preferenceKey === notificationToastPreferenceKey)?.value
  return value === 'ActionRequired' || value === 'Off' ? value : 'All'
}

export function shouldShowNotificationToast(value: UserNotification, mode: NotificationToastMode) {
  if (mode === 'Off') return false
  return mode === 'All' || (value.requiresAction && !value.resolvedAt)
}

export function notificationDesktopAlertMode(preferences?: UserPreferenceSet): NotificationDesktopAlertMode {
  return preferences?.values.find(item => item.preferenceKey === notificationDesktopAlertPreferenceKey)?.value === 'Enabled'
    ? 'Enabled'
    : 'Off'
}

export function shouldShowDesktopAlert(value: UserNotification, mode: NotificationDesktopAlertMode) {
  return mode === 'Enabled' && value.requiresAction && !value.resolvedAt
}
