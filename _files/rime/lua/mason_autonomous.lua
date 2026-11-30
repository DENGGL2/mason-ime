-- Infer replacements of the last committed Chinese text from this session's
-- events. No document text, global keyboard hooks or network access is used.
local M = {}
local IDLE_SECONDS, COMPOSING_SECONDS = 10, 30

local function now(env)
  return env.autonomous_clock and env.autonomous_clock() or os.time()
end

local function han_length(text)
  if type(text) ~= 'string' then return nil end
  local count = 0
  for _, code in utf8.codes(text) do
    if not (code >= 0x3400 and code <= 0x9fff
        or code >= 0x20000 and code <= 0x3134f) then return nil end
    count = count + 1
  end
  return count
end

function M.forget(env) env.autonomous_last = nil end

function M.remember(env, snapshot, token)
  M.forget(env)
  if not env.autonomous_enabled or not snapshot then return end
  local length = han_length(snapshot.text)
  if not length or length == 0 then return end
  local saved = {}
  for key, value in pairs(snapshot) do saved[key] = value end
  saved.length, saved.deleted, saved.token = length, 0, token
  saved.deadline, saved.composing = now(env) + IDLE_SECONDS, false
  env.autonomous_last = saved
end

function M.observe(key, env, current_scope)
  if not env.autonomous_enabled or key:release() then return end
  local last, context = env.autonomous_last, env.engine.context
  if not last then return end
  local time = now(env)
  if time > last.deadline or time < last.deadline - COMPOSING_SECONDS
      or current_scope ~= last.scope or context:get_option('ascii_mode') then
    M.forget(env); return
  end
  local code = key.keycode
  if key:ctrl() or key:alt() or key:shift() then M.forget(env); return end
  if context.input == '' then
    if code == 0xff08 then
      last.deleted = last.deleted + 1
      last.composing = false
      if last.deleted > last.length then M.forget(env) end
    elseif last.deleted > 0 and (code >= 97 and code <= 122 or code == 39) then
      last.composing, last.deadline = true, time + COMPOSING_SECONDS
    else M.forget(env) end
    return
  end
  if not last.composing then M.forget(env); return end
  -- Candidate browsing and pinyin backspace remain ordinary IME operations.
  if not (code >= 97 and code <= 122 or code == 39 or code == 0xff08
      or code >= 49 and code <= 57 or code >= 0xffb1 and code <= 0xffb9
      or code == 32 or code == 59 or code == 45 or code == 61 or code == 43
      or code >= 0xff52 and code <= 0xff56 or code == 0xffab or code == 0xffad) then
    M.forget(env)
  end
end

function M.correct(env, replacement)
  local last = env.autonomous_last
  if not last or not env.autonomous_enabled then return nil end
  M.forget(env)
  local time = now(env)
  if not replacement or not last.composing or last.deleted < 1 or last.deleted > last.length
      or last.scope ~= replacement.scope or time > last.deadline
      or time < last.deadline - COMPOSING_SECONDS then return nil end
  local length = han_length(replacement.text)
  if not length or length == 0 then return nil end
  local offset = utf8.offset(last.text, last.length - last.deleted + 1)
  local complete = last.text:sub(1, offset - 1) .. replacement.text
  if #complete > 512 then return nil end
  -- The original raw code is the lookup key, even when it was a typo.
  -- Keep at most one observation for a chain of edits to the same text.
  local snapshot = {code=last.code, text=complete, preedit=last.preedit,
                    corrected=last.corrected, scope=last.scope}
  local unchanged = complete == last.text and last.token and last.token.source == 'autonomous'
  return {snapshot=snapshot, previous=last.token, unchanged=unchanged}
end

return M
