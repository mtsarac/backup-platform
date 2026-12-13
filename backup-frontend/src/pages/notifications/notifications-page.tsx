import { Card } from '@/components/ui/card'
import { ChannelsSection } from '@/features/notifications/channels-section'
import { DeliveriesSection } from '@/features/notifications/deliveries-section'
import { PolicySection } from '@/features/notifications/policy-section'

export function NotificationsPage() {
  return <div className="space-y-6">
    <Card padding="lg"><PolicySection /></Card>
    <Card padding="lg"><ChannelsSection /></Card>
  </div>
}

export function DeliveriesPage() {
  return <div className="space-y-6">
    <Card padding="lg"><DeliveriesSection /></Card>
  </div>
}
