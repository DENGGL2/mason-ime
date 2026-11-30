-- Hide the decorative soft cursor without resetting the candidate menu on every key.
local M = {}
local learning = require('mason_learning')

local function hide_cursor(context)
    if context:get_option("soft_cursor") then
        context:set_option("soft_cursor", false)
    end
end

function M.init(env)
    hide_cursor(env.engine.context)
    env.emoji_enabled = learning.option(env, 'mason_input/emoji')
    if env.emoji_enabled ~= nil then env.engine.context:set_option('emoji', env.emoji_enabled) end
    local config = env.engine.schema.config
    if config:get_bool('mason_shuangpin/semicolon') then
        env.double = require('mason_shuangpin')
        env.double_codes = env.double.load(config)
    end
    learning.attach(env)
end

function M.fini(env) learning.detach(env) end

function M.func(key, env)
    hide_cursor(env.engine.context)
    if env.emoji_enabled ~= nil and env.engine.context:get_option('emoji') ~= env.emoji_enabled then
        env.engine.context:set_option('emoji', env.emoji_enabled)
    end
    if env.double_codes and key.keycode == 59 and not (key:release() or key:ctrl() or key:alt() or key:shift())
        and env.double.spell_semicolon(env.engine.context, env.double_codes) then return 1 end
    learning.observe(key, env)
    if not key:release() and key:ctrl() and (key.keycode == 116 or key.keycode == 84) then return 0 end
    return 2 -- kNoop: keep the current page and continue normal key handling.
end

return M
