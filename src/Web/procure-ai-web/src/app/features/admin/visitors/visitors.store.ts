import { computed, inject } from '@angular/core';
import { patchState, signalStore, withComputed, withMethods, withState } from '@ngrx/signals';
import { VisitorReportDto } from '../../../api/access/models/visitor-report-dto';
import { VisitorsService } from '../../../api/access/services/visitors.service';
import { Logger } from '../../../core/logging/logger';
import { withCache } from '../../../core/state/with-cache';
import { withRequestStatus } from '../../../core/state/with-request-status';

const DAY_MS = 86_400_000;
const SOUTH_AFRICA_MS = 2 * 3_600_000;
/** Above this many days the chart shows weeks: a column per day would be too thin to see. */
const MAX_DAILY_COLUMNS = 31;

/** The periods the page offers, in days (today included). */
export const PERIODS = [
  { days: 7, label: '7 days' },
  { days: 30, label: '30 days' },
  { days: 90, label: '90 days' },
  { days: 365, label: '12 months' },
] as const;

export interface VisitorColumn {
  from: string;
  to: string;
  visitors: number;
}

/** The South African calendar day `daysAgo` days before `now`, as `yyyy-MM-dd`. */
export const southAfricanDay = (now: number, daysAgo = 0): string => new Date(now + SOUTH_AFRICA_MS - daysAgo * DAY_MS).toISOString().slice(0, 10);

/** The site owner's visitor statistics. Keeps showing the previous period while another one loads. */
export const VisitorsStore = signalStore(
  { providedIn: 'root' },
  withState<{ report: VisitorReportDto | null; days: number }>({ report: null, days: 30 }),
  withRequestStatus(),
  withCache(),
  withComputed(({ report }) => ({
    weekly: computed(() => (report()?.days.length ?? 0) > MAX_DAILY_COLUMNS),
    /** One column per day, or per seven days (ending today) for long periods. */
    columns: computed<VisitorColumn[]>(() => {
      const days = report()?.days ?? [];
      const size = days.length > MAX_DAILY_COLUMNS ? 7 : 1;
      const columns: VisitorColumn[] = [];
      for (let end = days.length; end > 0; end -= size) {
        const part = days.slice(Math.max(0, end - size), end);
        columns.unshift({ from: part[0].day, to: part[part.length - 1].day, visitors: part.reduce((sum, d) => sum + d.visitors, 0) });
      }
      return columns;
    }),
  })),
  withMethods((store) => {
    const api = inject(VisitorsService);
    const log = inject(Logger).withSource('VisitorsStore');
    let latest = 0;

    const load = async (days = store.days()): Promise<void> => {
      const call = ++latest;
      const epoch = store.cacheEpoch();
      const outdated = () => call !== latest || epoch !== store.cacheEpoch();
      patchState(store, { days });
      store.setLoading();
      try {
        const now = Date.now();
        const report = await api.getVisitors({ from: southAfricanDay(now, days - 1), to: southAfricanDay(now) });
        if (!outdated()) {
          patchState(store, { report });
          store.setLoaded();
        }
      } catch (error) {
        if (!outdated()) {
          log.warn('Reading the visitors failed', error);
          store.setError(error, 'The visitors could not be loaded.');
        }
      }
    };
    return { load };
  }),
);

export type VisitorsStore = InstanceType<typeof VisitorsStore>;
