-- Use English comma or period right after recently typed ASCII text.
local M = {}
local ASCII_PUNCTUATION = {[44] = ",", [46] = "."}
local qpcNow

-- Use the Windows monotonic high-resolution clock when LuaJIT FFI is available.
local ffiOk, ffi = pcall(require, "ffi")
if ffiOk then
  local clockOk, clock = pcall(function()
    pcall(ffi.cdef, "int __stdcall QueryPerformanceCounter(long long *counter); int __stdcall QueryPerformanceFrequency(long long *frequency);")
    local kernel = ffi.load("kernel32")
    local frequency = ffi.new("long long[1]")
    assert(kernel.QueryPerformanceFrequency(frequency) ~= 0)
    local ticksPerSecond = tonumber(frequency[0])
    return function()
      local ticks = ffi.new("long long[1]")
      if kernel.QueryPerformanceCounter(ticks) == 0 then return nil end
      return tonumber(ticks[0]) / ticksPerSecond
    end
  end)
  if clockOk then qpcNow = clock end
end

local function is_ascii_tail(text)
  return text ~= nil and text:match("[A-Za-z0-9]$") ~= nil
end

local function now()
  if qpcNow then return qpcNow() end
  return os.time()
end

local function recently_typed_ascii(env)
  if not env.last_ascii_at then return false end
  local current = now()
  if not current then
    env.last_ascii_at = nil
    return false
  end
  -- Both values use the same monotonic clock; preserve sub-second precision.
  local elapsed = current - env.last_ascii_at
  if elapsed >= 0 and elapsed < 1 then return true end
  env.last_ascii_at = nil
  return false
end

function M.init(env)
  env.enabled = env.engine.schema.config:get_bool("mason_punctuation/enabled")
  env.last_ascii_at = nil
  env.commit_connection = env.engine.context.commit_notifier:connect(function(context)
    if not env.enabled or context:get_option("ascii_mode") or context:get_option("ascii_punct") then
      env.last_ascii_at = nil
      return
    end
    local text = context:get_commit_text()
    -- Adaptive punctuation commits should not extend the original one-second window.
    if text == "," or text == "." then return end
    local committed_at = now()
    env.last_ascii_at = text and text ~= "" and committed_at and is_ascii_tail(text) and committed_at or nil
  end)
end

function M.fini(env)
  if env.commit_connection then env.commit_connection:disconnect() end
end

function M.func(key, env)
  local context = env.engine.context
  if key:release() then return 2 end
  local code = key.keycode
  local modified = key:ctrl() or key:alt()
  local composing = context.input ~= ""
  local has_menu = context:has_menu()

  -- Slash is a literal character, never an adaptive punctuation candidate.
  if code == 47 and not modified and not key:shift() and not composing and not has_menu then
    env.last_ascii_at = nil
    env.engine:commit_text("/")
    return 1
  end

  if not env.enabled or context:get_option("ascii_mode") or context:get_option("ascii_punct") then
    env.last_ascii_at = nil
    return 2
  end
  if modified or key:shift() or composing or has_menu then
    env.last_ascii_at = nil
    return 2
  end

  local ascii = ASCII_PUNCTUATION[code]
  if not ascii then
    env.last_ascii_at = nil
    return 2
  end

  if recently_typed_ascii(env) then
    env.engine:commit_text(ascii)
    return 1
  end

  if code == 44 then
    env.engine:commit_text("，")
    return 1
  elseif code == 46 then
    env.engine:commit_text("。")
    return 1
  end
  return 2
end

return M
