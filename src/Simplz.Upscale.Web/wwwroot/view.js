// Shared by the 360 player, the clip form and the project editor.

function readTime(text) {
    const m = /^\s*(?:(?:(\d{1,2}):)?(\d{1,3}):)?(\d{1,6}(?:[.,]\d{1,3})?)\s*$/.exec(text ?? '');
    return m ? (m[1] || 0) * 3600 + (m[2] || 0) * 60 + parseFloat(m[3].replace(',', '.')) : NaN;
}

function writeTime(seconds, digits = 2) {
    const whole = Math.round(Math.max(0, seconds) * 10 ** digits) / 10 ** digits, minutes = Math.floor(whole / 60);
    const rest = String(+(whole - minutes * 60).toFixed(digits)).replace(/^(\d)(?=\.|$)/, '0$1');
    return minutes >= 60 ? `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, '0')}:${rest}` : `${minutes}:${rest}`;
}

// Attaches the encrypted stream to a video element. Returns something with destroy().
function openStream(video, address, options = {}) {
    if (window.Hls?.isSupported()) {
        const hls = new Hls({ maxBufferLength: 30, ...options });
        hls.loadSource(address);
        hls.attachMedia(video);
        return hls;
    }
    video.src = address;
    return { destroy() { video.removeAttribute('src'); video.load(); } };
}

// Draws a 360 video (one flat map of everything around) as seen in one direction.
class Sphere {
    static vertex = `attribute vec2 p; varying vec2 at; void main() { at = p; gl_Position = vec4(p, 0., 1.); }`;
    static fragment = `precision highp float; varying vec2 at;
        uniform sampler2D film, name; uniform mat3 turn; uniform vec4 lens; uniform float bend; uniform vec4 mark;
        const float PI = 3.14159265359;
        void main() {
            vec2 q = at * lens.xy + lens.zw;
            float r = dot(q, q);
            q *= 1. + bend * r * (.34 + .55 * r);
            vec3 d = normalize(turn * vec3(q, -1.));
            float lon = atan(d.x, -d.z), lat = asin(clamp(d.y, -1., 1.));
            vec3 colour = texture2D(film, vec2(fract(lon / (2. * PI) + .5), .5 - lat / PI)).rgb;
            if (mark.z > 0.) {
                float away = mod(lon - mark.x + PI, 2. * PI) - PI;
                vec2 m = vec2(away / mark.z, (mark.y - lat) / mark.w) * .5 + .5;
                if (m.x > 0. && m.x < 1. && m.y > 0. && m.y < 1.) { vec4 t = texture2D(name, m); colour = mix(colour, t.rgb, t.a * .5); }
            }
            gl_FragColor = vec4(colour, 1.);
        }`;

    constructor(canvas) {
        this.canvas = canvas;
        const gl = this.gl = canvas.getContext('webgl', { alpha: false, antialias: false });
        if (!gl) throw new Error('WebGL is not available');
        const program = gl.createProgram();
        for (const [type, text] of [[gl.VERTEX_SHADER, Sphere.vertex], [gl.FRAGMENT_SHADER, Sphere.fragment]]) {
            const shader = gl.createShader(type);
            gl.shaderSource(shader, text);
            gl.compileShader(shader);
            if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(shader));
            gl.attachShader(program, shader);
        }
        gl.linkProgram(program);
        gl.useProgram(program);
        gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
        gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
        const p = gl.getAttribLocation(program, 'p');
        gl.enableVertexAttribArray(p);
        gl.vertexAttribPointer(p, 2, gl.FLOAT, false, 0, 0);
        this.at = Object.fromEntries(['film', 'name', 'turn', 'lens', 'bend', 'mark'].map(n => [n, gl.getUniformLocation(program, n)]));
        this.film = this.texture(0);
        this.name = this.texture(1);
        gl.uniform1i(this.at.film, 0);
        gl.uniform1i(this.at.name, 1);
        this.mark = null;
    }

    texture(unit) {
        const gl = this.gl, texture = gl.createTexture();
        gl.activeTexture(gl.TEXTURE0 + unit);
        gl.bindTexture(gl.TEXTURE_2D, texture);
        for (const side of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, side, gl.CLAMP_TO_EDGE);
        for (const size of [gl.TEXTURE_MIN_FILTER, gl.TEXTURE_MAG_FILTER]) gl.texParameteri(gl.TEXTURE_2D, size, gl.LINEAR);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, 1, 1, 0, gl.RGB, gl.UNSIGNED_BYTE, new Uint8Array([0, 0, 0]));
        return texture;
    }

    // Writes the viewer's name, which then floats in the scene.
    write(text) {
        const picture = document.createElement('canvas'), pen = picture.getContext('2d');
        [picture.width, picture.height] = [1024, 96];
        pen.font = '600 56px system-ui, sans-serif';
        pen.textAlign = 'center'; pen.textBaseline = 'middle';
        pen.shadowColor = '#000'; pen.shadowBlur = 8; pen.fillStyle = '#fff';
        pen.fillText(text, 512, 48, 1000);
        const gl = this.gl;
        gl.activeTexture(gl.TEXTURE1);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, picture);
        this.mark = [0, 0];
    }

    // Takes the newest picture of the video, once for all views of a frame.
    take(video) {
        if (video.readyState < 2) return;
        const gl = this.gl;
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, this.film);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, gl.RGB, gl.UNSIGNED_BYTE, video);
    }

    // turn: 3 x 3, column by column. lens: half the width and height of the view as tangents, and its middle.
    draw(turn, lens, bend, box) {
        const gl = this.gl;
        gl.viewport(...box);
        gl.uniformMatrix3fv(this.at.turn, false, turn);
        gl.uniform4f(this.at.lens, ...lens);
        gl.uniform1f(this.at.bend, bend);
        gl.uniform4f(this.at.mark, this.mark?.[0] ?? 0, this.mark?.[1] ?? 0, this.mark ? .5 : 0, .047);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
    }

    // Degrees to the right and up; field is how many degrees fit in the longest side.
    look(yaw, pitch, field) {
        const w = this.canvas.width, h = this.canvas.height, most = Math.tan(field * Math.PI / 360);
        this.draw(Sphere.turn(yaw, pitch), [w >= h ? most : most * w / h, w >= h ? most * h / w : most, 0, 0], 0, [0, 0, w, h]);
    }

    static turn(yaw, pitch) {
        const a = yaw * Math.PI / 180, b = pitch * Math.PI / 180, [s, c, t, d] = [Math.sin(a), Math.cos(a), Math.sin(b), Math.cos(b)];
        return [c, 0, s, -s * t, d, c * t, -s * d, -t, c * d];
    }
}
