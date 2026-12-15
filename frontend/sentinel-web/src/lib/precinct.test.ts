import { shiftAt } from './precinct'

const at = (hour: number, minute = 0) => new Date(2026, 11, 15, hour, minute)

describe('shiftAt', () => {
  it('puts 07:00 to 18:59 on the day shift', () => {
    expect(shiftAt(at(7))).toBe('day')
    expect(shiftAt(at(12, 30))).toBe('day')
    expect(shiftAt(at(18, 59))).toBe('day')
  })

  it('puts 19:00 to 06:59 on the night watch', () => {
    expect(shiftAt(at(19))).toBe('night')
    expect(shiftAt(at(0))).toBe('night')
    expect(shiftAt(at(6, 59))).toBe('night')
  })
})
