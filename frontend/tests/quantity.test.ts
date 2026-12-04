import { describe, expect, it } from "vitest"
import { thresholdValue } from "@/features/materials/quantity"

describe("exact material threshold input", () => {
  it.each([
    ["", 0, null], ["  ", 6, null], ["0", 0, "0"], ["0.000", 3, "0.000"],
    [" 1.250 ", 3, "1.250"], ["999999999999.999999", 6, "999999999999.999999"],
  ])("preserves %j at precision %d", (input, precision, expected) => {
    expect(thresholdValue(input, precision)).toEqual({ value: expected, error: undefined })
  })

  it.each([
    ["1.0", 0], ["1.001", 2], ["-1", 6], ["1e3", 6], ["1000000000000", 6],
    ["1.0000001", 6], ["NaN", 6], ["1,25", 2],
  ])("rejects %j at precision %d without rounding", (input, precision) => {
    expect(thresholdValue(input, precision)).toMatchObject({ value: null, error: expect.any(String) })
  })
})
