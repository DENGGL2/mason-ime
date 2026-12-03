-- Preserve literal u on Enter, leave uu symbol codes to the symbol translator,
-- and remove colour metadata from Shift+Enter pinyin.
local M = {}
local learning = require('mason_learning')
local marker = utf8.char(0x2063)
function M.init(env)
  env.enabled = learning.option(env, 'mason_correction/enabled') == true
  env.radical_prefix = env.engine.schema.config:get_string('radical_lookup/prefix')
end
function M.func(key, env)
  if key:release() or key:ctrl() or key:alt()
      or (key.keycode ~= 0xff0d and key.keycode ~= 0xff8d) then return 2 end
  local context = env.engine.context
  -- Enter requests the exact typed letters, including the reverse-lookup u.
  -- This is independent of the optional pinyin correction/red-letter switch.
  local prefix, input = env.radical_prefix, context.input
  if not key:shift() and (prefix == 'u' or prefix == 'UU')
      and not context:get_option('ascii_mode') and input:sub(1, #prefix) == prefix
      and input:sub(1, 2) ~= 'uu'
      and input:sub(#prefix + 1):match('^[a-z]*$') then
    env.engine:commit_text(input)
    context:clear()
    return 1
  end
  if not env.enabled or not key:shift() then return 2 end
  local cand = context:get_selected_candidate()
  if not cand or not cand.preedit or not cand.preedit:find(marker, 1, true) then return 2 end
  env.engine:commit_text((cand.preedit:gsub(marker, '')))
  context:clear()
  return 1
end
return M
