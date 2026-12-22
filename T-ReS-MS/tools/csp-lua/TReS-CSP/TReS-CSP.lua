-- T-ReS CSP: read-only grid emitter for T-ReS MS.
-- Reads ac.getCar/ac.getSim and sends JSON schema "tres-csp" v1 by UDP to
-- 127.0.0.1:20778 at ~15 Hz. It never writes to the car or the session.

local socketOk, socket = pcall(require, 'socket')
local udp = nil
if socketOk and socket and socket.udp then
  udp = socket.udp()
  if udp then udp:setpeername('127.0.0.1', 20778) end
end

local timer = 0

local function esc(s)
  if s == nil then return '' end
  return tostring(s):gsub('\\', '\\\\'):gsub('"', '\\"'):gsub('\n', ' '):gsub('\r', ' ')
end

local function num(v)
  if v == nil then return 'null' end
  local n = tonumber(v)
  if n == nil or n ~= n or n == math.huge or n == -math.huge then return 'null' end
  return string.format('%.6g', n)
end

local function field(obj, name)
  if obj == nil then return nil end
  local ok, value = pcall(function() return obj[name] end)
  if ok then return value end
  return nil
end

local function call(fn, ...)
  if fn == nil then return nil end
  local ok, value = pcall(fn, ...)
  if ok then return value end
  return nil
end

function script.update(dt)
  if udp == nil then return end
  timer = timer + dt
  if timer < 1 / 15 then return end
  timer = 0

  local sim = call(ac.getSim)
  local carsCount = 0
  if sim ~= nil then carsCount = tonumber(field(sim, 'carsCount')) or 0 end
  if carsCount <= 0 then carsCount = 1 end
  if carsCount > 60 then carsCount = 60 end

  local parts = {}
  for i = 0, carsCount - 1 do
    local car = call(ac.getCar, i)
    if car ~= nil then
      local pos = field(car, 'position')
      local x, y, z = nil, nil, nil
      if pos ~= nil then x, y, z = field(pos, 'x'), field(pos, 'y'), field(pos, 'z') end
      parts[#parts + 1] = string.format(
        '{"index":%d,"isPlayer":%s,"driverName":"%s","carName":"%s","position":%s,' ..
        '"lapCount":%s,"bestLapMs":%s,"lastLapMs":%s,"x":%s,"y":%s,"z":%s,' ..
        '"spline":%s,"speedKmh":%s,"gas":%s,"brake":%s,"gear":%s,"inPitlane":%s}',
        i,
        i == 0 and 'true' or 'false',
        esc(call(ac.getDriverName, i)),
        esc(call(ac.getCarName, i) or field(car, 'name')),
        num(field(car, 'racePosition')),
        num(field(car, 'lapCount')),
        num(field(car, 'bestLapTimeMs')),
        num(field(car, 'previousLapTimeMs')),
        num(x), num(y), num(z),
        num(field(car, 'splinePosition')),
        num(field(car, 'speedKmh')),
        num(field(car, 'gas')),
        num(field(car, 'brake')),
        num(field(car, 'gear')),
        field(car, 'isInPitlane') and 'true' or 'false')
    end
  end

  if #parts == 0 then return end
  local track = call(ac.getTrackID) or ''
  local layout = call(ac.getTrackLayout) or ''
  local trackLength = sim ~= nil and field(sim, 'trackLength') or nil
  local payload = string.format(
    '{"schema":"tres-csp","version":1,"track":"%s","layout":"%s",' ..
    '"trackLengthMeters":%s,"cars":[%s]}',
    esc(track), esc(layout), num(trackLength), table.concat(parts, ','))
  pcall(function() udp:send(payload) end)
end
