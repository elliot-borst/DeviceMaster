package io.github.elliotborst.devicemaster.kiosk

/**
 * The little JSON the kiosk API needs: one flat object of strings, numbers, booleans and nulls.
 * Kept dependency-free (and off Android's org.json) so it runs in plain JVM unit tests.
 */
object MiniJson {
    class ParseException(message: String) : Exception(message)

    /** Parses a flat JSON object. Nested objects and arrays are rejected. */
    fun parseObject(text: String): Map<String, Any?> {
        val p = Parser(text)
        val result = p.obj()
        p.ws()
        if (!p.end()) throw ParseException("trailing characters")
        return result
    }

    fun write(map: Map<String, Any?>): String = buildString {
        append('{')
        map.entries.forEachIndexed { i, (k, v) ->
            if (i > 0) append(',')
            str(k)
            append(':')
            value(v)
        }
        append('}')
    }

    private fun StringBuilder.value(v: Any?) {
        when (v) {
            null -> append("null")
            is Boolean, is Int, is Long -> append(v.toString())
            is Number -> append(v.toDouble().let { if (it.isFinite()) it.toString() else "null" })
            is String -> str(v)
            is List<*> -> { append('['); v.forEachIndexed { i, e -> if (i > 0) append(','); value(e) }; append(']') }
            is Map<*, *> -> append(write(v.entries.associate { it.key.toString() to it.value }))
            else -> str(v.toString())
        }
    }

    private fun StringBuilder.str(s: String) {
        append('"')
        for (c in s) when {
            c == '"' -> append("\\\"")
            c == '\\' -> append("\\\\")
            c == '\n' -> append("\\n")
            c == '\r' -> append("\\r")
            c == '\t' -> append("\\t")
            c < ' ' || c == '<' || c == '>' || c == '&' -> append("\\u%04x".format(c.code))
            else -> append(c)
        }
        append('"')
    }

    private class Parser(val s: String) {
        var i = 0
        fun end() = i >= s.length
        fun ws() { while (i < s.length && s[i].isWhitespace()) i++ }
        fun expect(c: Char) { ws(); if (end() || s[i] != c) throw ParseException("expected '$c'"); i++ }

        fun obj(): Map<String, Any?> {
            expect('{')
            val m = LinkedHashMap<String, Any?>()
            ws()
            if (!end() && s[i] == '}') { i++; return m }
            while (true) {
                ws()
                val key = string()
                expect(':')
                m[key] = value()
                ws()
                if (end()) throw ParseException("unterminated object")
                when (s[i++]) {
                    ',' -> continue
                    '}' -> return m
                    else -> throw ParseException("expected ',' or '}'")
                }
            }
        }

        fun value(): Any? {
            ws()
            if (end()) throw ParseException("missing value")
            return when (val c = s[i]) {
                '"' -> string()
                't' -> word("true", true)
                'f' -> word("false", false)
                'n' -> word("null", null)
                '{', '[' -> throw ParseException("nested values are not accepted")
                else -> if (c == '-' || c.isDigit()) number() else throw ParseException("unexpected '$c'")
            }
        }

        fun word(w: String, v: Any?): Any? {
            if (!s.startsWith(w, i)) throw ParseException("unexpected token")
            i += w.length
            return v
        }

        fun number(): Any {
            val start = i
            while (i < s.length && (s[i].isDigit() || s[i] in "+-.eE")) i++
            val t = s.substring(start, i)
            return t.toLongOrNull() ?: t.toDoubleOrNull() ?: throw ParseException("bad number")
        }

        fun string(): String {
            if (end() || s[i] != '"') throw ParseException("expected string")
            i++
            val b = StringBuilder()
            while (true) {
                if (end()) throw ParseException("unterminated string")
                val c = s[i++]
                when {
                    c == '"' -> return b.toString()
                    c == '\\' -> {
                        if (end()) throw ParseException("bad escape")
                        when (val e = s[i++]) {
                            '"', '\\', '/' -> b.append(e)
                            'n' -> b.append('\n')
                            'r' -> b.append('\r')
                            't' -> b.append('\t')
                            'b' -> b.append('\b')
                            'f' -> b.append('\u000c')
                            'u' -> {
                                if (i + 4 > s.length) throw ParseException("bad escape")
                                b.append(s.substring(i, i + 4).toIntOrNull(16)?.toChar() ?: throw ParseException("bad escape"))
                                i += 4
                            }
                            else -> throw ParseException("bad escape")
                        }
                    }
                    c < ' ' -> throw ParseException("control character in string")
                    else -> b.append(c)
                }
            }
        }
    }
}
