/*
    Copyright (c) 2009-2011 250bpm s.r.o.
    Copyright (c) 2007-2009 iMatix Corporation
    Copyright (c) 2011 VMware, Inc.
    Copyright (c) 2007-2015 Other contributors as noted in the AUTHORS file

    This file is part of 0MQ.

    0MQ is free software; you can redistribute it and/or modify it under
    the terms of the GNU Lesser General Public License as published by
    the Free Software Foundation; either version 3 of the License, or
    (at your option) any later version.

    0MQ is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Lesser General Public License for more details.

    You should have received a copy of the GNU Lesser General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/

using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace NetMQ.Core.Patterns.Utils
{
    /// <summary>
    /// This class manages a set of inbound pipes. On receive it performs fair
    /// queueing so that senders gone berserk won't cause denial of
    /// service for decent senders.
    /// </summary>
    internal class FairQueueing
    {
        /// <summary>
        /// Inbound pipes.
        /// </summary>
        private readonly List<Pipe> m_pipes;

        /// <summary>
        /// Number of active pipes. All the active pipes are located at the
        /// beginning of the pipes array.
        /// </summary>
        private int m_active;

        /// <summary>
        /// Index of the next bound pipe to read a message from.
        /// </summary>
        private int m_current;

        /// <summary>
        /// If true, part of a multipart message was already received, but
        /// there are following parts still waiting in the current pipe.
        /// </summary>
        private bool m_more;

        public FairQueueing()
        {
            m_pipes = new List<Pipe>();
        }

        public void Attach(Pipe pipe)
        {
            pipe.FairQueueingIndex = m_pipes.Count;
            m_pipes.Add(pipe);
            Swap(m_active, m_pipes.Count - 1);
            m_active++;
        }

        /// <summary>
        /// The position of the pipe in <see cref="m_pipes"/>, or -1 if it is not attached here.
        /// Constant time: each pipe carries its own position.
        /// </summary>
        private int IndexOf(Pipe pipe)
        {
            int index = pipe.FairQueueingIndex;
            return index >= 0 && index < m_pipes.Count && m_pipes[index] == pipe ? index : -1;
        }

        /// <summary>
        /// Swap two pipes in <see cref="m_pipes"/> and record their new positions.
        /// </summary>
        private void Swap(int index1, int index2)
        {
            if (index1 == index2)
                return;

            Pipe pipe1 = m_pipes[index1];
            Pipe pipe2 = m_pipes[index2];
            m_pipes[index1] = pipe2;
            m_pipes[index2] = pipe1;
            pipe2.FairQueueingIndex = index1;
            pipe1.FairQueueingIndex = index2;
        }

        /// <summary>
        /// This gets called by ProcessPipeTermAck or XTerminated to respond to the termination of the given pipe.
        /// </summary>
        /// <param name="pipe">the pipe that was terminated</param>
        public void Terminated(Pipe pipe)
        {
            int index = IndexOf(pipe);
            if (index < 0)
                return;

            // Remove the pipe from the list; adjust number of active pipes
            // accordingly.
            if (index < m_active)
            {
                m_active--;
                Swap(index, m_active);
                if (m_current == m_active)
                    m_current = 0;
            }

            // As in libzmq, move the pipe to the end and drop it there, so the others keep their places.
            Swap(pipe.FairQueueingIndex, m_pipes.Count - 1);
            m_pipes.RemoveAt(m_pipes.Count - 1);
            pipe.FairQueueingIndex = -1;
        }

        public void Activated(Pipe pipe)
        {
            // Move the pipe to the list of active pipes.
            Swap(IndexOf(pipe), m_active);
            m_active++;
        }

        public bool Recv(ref Msg msg)
        {
            return RecvPipe(ref msg, out _);
        }

        public bool RecvPipe(ref Msg msg, [NotNullWhen(returnValue: true)] out Pipe? pipe)
        {
            pipe = null;

            // Deallocate old content of the message.
            msg.Close();

            // Round-robin over the pipes to get the next message.
            while (m_active > 0)
            {
                // Try to fetch new message. If we've already read part of the message
                // subsequent part should be immediately available.
                bool fetched = m_pipes[m_current].Read(ref msg);

                // Note that when message is not fetched, current pipe is deactivated
                // and replaced by another active pipe. Thus we don't have to increase
                // the 'current' pointer.
                if (fetched)
                {
                    pipe = m_pipes[m_current];

                    m_more = msg.HasMore;
                    if (!m_more)
                        m_current = m_active > 0 ? (m_current + 1) % m_active : 0;
                    return true;
                }

                // Check the atomicity of the message.
                // If we've already received the first part of the message
                // we should get the remaining parts without blocking.
                Debug.Assert(!m_more);

                m_active--;
                Swap(m_current, m_active);
                if (m_current == m_active)
                    m_current = 0;
            }

            // No message is available. Initialise the output parameter
            // to be a 0-byte message.
            msg.InitEmpty();
            return false;
        }

        public bool HasIn()
        {
            // There are subsequent parts of the partly-read message available.
            if (m_more)
                return true;

            // Note that messing with current doesn't break the fairness of fair
            // queueing algorithm. If there are no messages available current will
            // get back to its original value. Otherwise it'll point to the first
            // pipe holding messages, skipping only pipes with no messages available.
            while (m_active > 0)
            {
                if (m_pipes[m_current].CheckRead())
                    return true;

                // Deactivate the pipe.
                m_active--;
                Swap(m_current, m_active);
                if (m_current == m_active)
                    m_current = 0;
            }

            return false;
        }
    }
}
