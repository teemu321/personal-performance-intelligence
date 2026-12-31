# Probe findings

From the probe run of 2026-12-27, maintained by hand. "Verified" and "Wrong" are based on real responses unless the evidence says otherwise. Findings that describe one account, such as how far its history reaches, are left out.

## Assumptions that proved wrong

| Assumption | Evidence |
|---|---|
| Garmin training load is not exposed at all (architecture.md) | Per-activity load is returned: `$[].activityTrainingLoad`, `$.summaryDTO.activityTrainingLoad`. |
| A date without data returns 404 | Statuses of windows without data: HTTP 200: 123, HTTP 204: 66. |
| FIT session contains VO2max | VO2max is not a named Session field. It could still be in an undocumented field, which the report lists as unknown_N. |
| FIT session contains recovery time | Recovery time is not a named Session field. It could still be in an undocumented field, which the report lists as unknown_N. |
| Weight data contains body composition | HTTP 200, none of these fields had a value. |

## Verified

| Assumption | Evidence |
|---|---|
| The token response is the JWT as plain text | Checked from the token response. |
| The token is valid for 24 h | exp was 24.0 h away. Garmin's FAQ: 24 h or until the key expires, whichever is first. |
| The API is GET only | Based on the methods in the OpenAPI document. |
| Response fields may be null or missing | 106 of 979 observed field paths were null or missing at least once. |
| Training Readiness, Training Status and acute/chronic load are not available | No such field in any response. |
| FIT records contain watch running power | Fields: AccumulatedPower, Lap.AvgPower, Lap.MaxPower, Lap.NormalizedPower, Power, Session.AvgPower, Session.MaxPower, Session.NormalizedPower, Split.AvgPower, Split.MaxPower, Split.NormalizedPower, SplitSummary.AvgPower, SplitSummary.MaxPower, SplitSummary.NormalizedPower, TimeInZone.FunctionalThresholdPower, TimeInZone.PowerZoneHighBoundary, TimeInZone.TimeInPowerZone, ZonesTarget.FunctionalThresholdPower. |
| FIT records contain running dynamics (HRM-Pro) | Fields: Lap.AvgVerticalOscillation, Session.AvgVerticalOscillation, Split.AvgVerticalOscillation, SplitSummary.AvgVerticalOscillation, VerticalOscillation, StanceTime, Lap.AvgStanceTimePercent, Session.AvgStanceTimePercent, StanceTimePercent, Lap.AvgStepLength, Session.AvgStepLength, Split.AvgStepLength, SplitSummary.AvgStepLength, StepLength. |
| FIT session contains training effect | Fields: TotalAnaerobicTrainingEffect, TotalTrainingEffect. |
| A daily VO2max endpoint returns data | Fields with values: `$[].generic.vo2MaxPreciseValue`, `$[].generic.vo2MaxValue`. |
| `/usersummary-service/stats/steps/daily/{startDate}/{endDate}` accepts at most 28 days per call | OpenAPI document: 28 days. A 28-day call succeeded; longer ranges were not tried. |
| `/usersummary-service/stats/stress/daily/{startDate}/{endDate}` accepts at most 28 days per call | OpenAPI document: 28 days. A 28-day call succeeded; longer ranges were not tried. |
| `/sleep-service/sleep/dailySleepSummariesByDate` accepts at most 31 days per call | OpenAPI document: 31 days. A 31-day call succeeded; longer ranges were not tried. |
| `/wellness-service/wellness/bodyBattery/reports/daily` accepts at most 31 days per call | OpenAPI document: 31 days. A 31-day call succeeded; longer ranges were not tried. |
| `/usersummary-service/stats/hydration/daily/{startDate}/{endDate}` accepts at most 31 days per call | OpenAPI document: 31 days. A 31-day call succeeded; longer ranges were not tried. |
| `/usersummary-service/v2/dailysummaries` accepts at most 365 days per call | OpenAPI document: 365 days. A 365-day call succeeded; longer ranges were not tried. |

## Not verified

| Assumption | Evidence |
|---|---|
| No refresh token | Documented in Garmin's FAQ; the probe only sees a single token string. |
| Rate limits are unpublished | Garmin's FAQ confirms limits exist but gives no numbers. This run: 480 requests in 483 s, 429 responses: 0. |
| `/hrv-service/hrv/daily/{fromDate}/{toDate}` accepts at most 28 days per call | OpenAPI document: no limit stated. A 28-day call succeeded; longer ranges were not tried. |
